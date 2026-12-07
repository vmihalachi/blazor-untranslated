using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Blazor.Untranslated;

/// <summary>
/// Fails the build when a component renders literal text instead of a resource. It reads the C# that the
/// Razor compiler generates from each <c>.razor</c> file and inspects what reaches <c>RenderTreeBuilder</c>:
/// markup, text content, visible attributes and text parameters of components. Text that letters remain in,
/// after removing the allowed terms in the <c>UntranslatedAllowedTerms</c> MSBuild property (separated by
/// commas), is reported at the <c>.razor</c> file. <c>UntranslatedTextAttributes</c> adds attribute and
/// parameter names to the default set.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LiteralTextAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "UNT001";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Text must come from a resource",
        messageFormat: "Literal text \"{0}\" must come from a resource",
        category: "Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "User-visible text in Blazor components comes from localized resources, so that every page can be translated. Terms that are the same in every language go in the UntranslatedAllowedTerms MSBuild property.",
        helpLinkUri: "https://github.com/vmihalachi/blazor-untranslated#readme");

    // HTML attributes people see or hear, and component parameters that carry visible text.
    private static readonly ImmutableHashSet<string> DefaultTextAttributes = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "title",
        "alt",
        "placeholder",
        "label",
        "aria-label",
        "aria-description",
        "aria-roledescription",
        "aria-valuetext",
        "aria-placeholder",
        "description",
        "text");

    private static readonly Regex Comment = new("<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    // The name must end after "script" or "style": <style-guide> is a custom element with text.
    private static readonly Regex ScriptOrStyle = new(@"<(script|style)(?=[\s/>]).*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Tag = new(@"<(?:""[^""]*""|'[^']*'|[^'"">])*>", RegexOptions.CultureInvariant);
    private static readonly Regex Attribute = new(@"([\w:-]+)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.CultureInvariant);
    // A name has two characters or more: "R&D; team" holds no reference.
    private static readonly Regex CharacterReference = new("&(?:#[0-9]+|#[xX][0-9A-Fa-f]+|[A-Za-z][A-Za-z0-9]+);", RegexOptions.CultureInvariant);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.CultureInvariant);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        // Razor output is generated code, which analyzers skip unless asked.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var builder = start.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder");
            if (builder is null)
            {
                return;
            }

            var options = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
            var allowed = List(options, "UntranslatedAllowedTerms")
                .OrderByDescending(term => term.Length)
                .ToImmutableArray();
            var textAttributes = DefaultTextAttributes.Union(List(options, "UntranslatedTextAttributes"));
            var razorFiles = start.Options.AdditionalFiles
                .Where(file => file.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
                .ToImmutableArray();

            start.RegisterSemanticModelAction(model => Analyze(model, builder, allowed, textAttributes, razorFiles));
        });
    }

    // Commas separate the items: the analyzer config that carries MSBuild properties treats ';' and '#' as the
    // start of a comment.
    private static IEnumerable<string> List(AnalyzerConfigOptions options, string property)
    {
        options.TryGetValue("build_property." + property, out var value);
        return (value ?? "")
            .Split(',')
            .Select(item => item.Trim())
            .Where(item => item.Length > 0);
    }

    private static void Analyze(
        SemanticModelAnalysisContext context,
        INamedTypeSymbol builder,
        ImmutableArray<string> allowed,
        ImmutableHashSet<string> textAttributes,
        ImmutableArray<AdditionalText> razorFiles)
    {
        var root = context.SemanticModel.SyntaxTree.GetRoot(context.CancellationToken);
        var razorPath = RazorSourcePath(root) ?? DeclarationSourcePath(context.SemanticModel, root, context.CancellationToken);
        if (razorPath is null)
        {
            return;
        }

        var source = razorFiles.FirstOrDefault(file => SamePath(file.Path, razorPath))?.GetText(context.CancellationToken);
        // The parts of the .razor file where no markup text can be: the C# words and strings written in it (handler
        // names, bind expressions, @inject lines, @code members), and every occurrence already reported.
        var taken = source is null
            ? new List<TextSpan>()
            : ComponentRoots(context.SemanticModel, root, context.CancellationToken)
                .SelectMany(part => part.DescendantTokens())
                .Where(IsWordOrString)
                .Select(token => Mapped(token, razorPath, source))
                .OfType<TextSpan>()
                .ToList();
        // The elements open at each call. The calls come in document order, and Razor closes every element in
        // the method or lambda that opens it.
        var open = new Stack<string?>();

        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method
                || !SymbolEqualityComparer.Default.Equals(method.ContainingType, builder))
            {
                continue;
            }

            // An expression inside <script> or <style> splits the element into OpenElement, one call for each
            // piece of content and CloseElement. That content is code, not text.
            if (method.Name == "OpenElement" && invocation.ArgumentList.Arguments.Count == 2)
            {
                open.Push(context.SemanticModel.GetConstantValue(invocation.ArgumentList.Arguments[1].Expression, context.CancellationToken).Value as string);
                continue;
            }

            if (method.Name == "CloseElement")
            {
                if (open.Count > 0)
                {
                    open.Pop();
                }

                continue;
            }

            if (method.Name is "AddContent" or "AddMarkupContent" && open.Count > 0 && IsScriptOrStyle(open.Peek()))
            {
                continue;
            }

            foreach (var runs in VisibleTexts(context.SemanticModel, root, textAttributes, method.Name, invocation.ArgumentList.Arguments))
            {
                // A joined run is HTML as Razor copied it from the attribute: its entities are shown decoded.
                var shown = runs
                    .Select(run => (Text: Whitespace.Replace(run.Joined ? Decode(run.Text) : run.Text, " ").Trim(), Written: run.Text.Trim(), run.Literal, run.Joined))
                    .Where(run => run.Text.Length > 0)
                    .ToList();
                var text = string.Join(" ... ", shown.Select(run => run.Text));
                if (HasLetters(text, allowed))
                {
                    // The error points at the first run with words in it. It is searched for as Razor copied it from
                    // the file (a line break, two spaces), then as shown, then, for a joined run, as its first
                    // literal. The literal of a markup text is the whole block of markup: it is not searched for.
                    var at = shown.FirstOrDefault(run => HasLetters(run.Text, allowed));
                    if (at.Text is null)
                    {
                        at = shown[0];
                    }

                    var written = at.Joined
                        ? new[] { at.Written, at.Text, Whitespace.Replace(at.Literal.ValueText, " ").Trim() }
                        : new[] { at.Written, at.Text };
                    context.ReportDiagnostic(Diagnostic.Create(Rule, Locate(razorPath, source, written, at.Literal, taken), Shorten(text)));
                }
            }
        }
    }

    private static bool IsScriptOrStyle(string? element) =>
        string.Equals(element, "script", StringComparison.OrdinalIgnoreCase)
        || string.Equals(element, "style", StringComparison.OrdinalIgnoreCase);

    // Punctuation is left out: a ')' that Razor maps next to an expression can sit on a real ')' in the markup.
    private static bool IsWordOrString(SyntaxToken token) =>
        token.IsKind(SyntaxKind.IdentifierToken)
        || SyntaxFacts.IsKeywordKind(token.Kind())
        || token.IsKind(SyntaxKind.StringLiteralToken)
        || token.IsKind(SyntaxKind.InterpolatedStringTextToken)
        || token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken)
        || token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken)
        || token.IsKind(SyntaxKind.Utf8StringLiteralToken)
        || token.IsKind(SyntaxKind.Utf8SingleLineRawStringLiteralToken)
        || token.IsKind(SyntaxKind.Utf8MultiLineRawStringLiteralToken);

    // The files that can hold C# written in the component: the generated file itself and every other file that
    // declares one of its types. A Razor compiler that writes the component's declarations (@page, @attribute,
    // @code members) to a second generated file makes both of them parts of the same partial class.
    private static IEnumerable<SyntaxNode> ComponentRoots(SemanticModel model, SyntaxNode root, CancellationToken cancellation)
    {
        var parts = root
            .DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
            .OfType<BaseTypeDeclarationSyntax>()
            .SelectMany(type => model.GetDeclaredSymbol(type, cancellation)?.DeclaringSyntaxReferences ?? ImmutableArray<SyntaxReference>.Empty)
            .Select(part => part.SyntaxTree)
            .Where(tree => tree != root.SyntaxTree)
            .Distinct();

        return new[] { root }.Concat(parts.Select(tree => tree.GetRoot(cancellation)));
    }

    // Razor writes the source file's path into a #pragma checksum at the top of every generated file.
    private static string? RazorSourcePath(SyntaxNode root)
    {
        foreach (var trivia in root.GetLeadingTrivia())
        {
            if (trivia.GetStructure() is PragmaChecksumDirectiveTriviaSyntax checksum
                && checksum.File.ValueText.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
            {
                return checksum.File.ValueText;
            }
        }

        return null;
    }

    // The .razor file of a second generated file, which has no checksum: the .NET 11 SDK writes the declarations of
    // a component (@code members among them) there. It is the file of another part of the component that has a
    // checksum, when this one maps C# to it with #line. A hand-written code-behind file has no #line and stays
    // unchecked.
    private static string? DeclarationSourcePath(SemanticModel model, SyntaxNode root, CancellationToken cancellation)
    {
        var mappedFiles = root.DescendantTrivia()
            .Select(trivia => trivia.GetStructure() switch
            {
                LineDirectiveTriviaSyntax line => line.File.ValueText,
                LineSpanDirectiveTriviaSyntax span => span.File.ValueText,
                _ => null,
            })
            .OfType<string>()
            .ToList();

        return ComponentRoots(model, root, cancellation)
            .Skip(1)
            .Select(RazorSourcePath)
            .FirstOrDefault(path => path is not null && mappedFiles.Any(file => SamePath(file, path)));
    }

    // Each text that gets one diagnostic, as its runs: the pieces of literal text between expressions, each with
    // the literal token it starts at. Most texts are a single run. A joined run is literals of a concatenation
    // put together: Razor's copy of a mixed attribute value as written in the file, entities included.
    private static IEnumerable<IReadOnlyList<(string Text, SyntaxToken Literal, bool Joined)>> VisibleTexts(
        SemanticModel model,
        SyntaxNode root,
        ImmutableHashSet<string> textAttributes,
        string method,
        SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        switch (method)
        {
            case "AddMarkupContent" when arguments.Count == 2:
            case "AddContent" when arguments.Count == 2 && IsMarkupString(model, arguments[1].Expression):
                return Literals(arguments[1].Expression)
                    .SelectMany(markup => MarkupTexts(markup.ValueText, textAttributes).Select(text => Run(text, markup)));
            case "AddContent" when arguments.Count == 2:
                return Literals(arguments[1].Expression).Select(literal => Run(literal.ValueText, literal));
            case "AddAttribute" or "AddComponentParameter" when arguments.Count == 3 && IsTextName(model, textAttributes, arguments[1].Expression):
                return AttributeTexts(arguments[2].Expression)
                    .Concat(CallSiteValues(model, root, arguments[2].Expression).SelectMany(AttributeTexts));
            default:
                return Enumerable.Empty<IReadOnlyList<(string, SyntaxToken, bool)>>();
        }
    }

    private static IReadOnlyList<(string Text, SyntaxToken Literal, bool Joined)> Run(string text, SyntaxToken literal) => new[] { (text, literal, false) };

    // Razor writes an attribute value that mixes text and expressions (alt="A photo of @Who") as one concatenation,
    // with a literal for each word: the whole value is one text. An operand that is not a literal ends a run, and
    // the literals it can evaluate to (the branches of @(open ? "a" : "b")) are texts of their own.
    private static IEnumerable<IReadOnlyList<(string Text, SyntaxToken Literal, bool Joined)>> AttributeTexts(ExpressionSyntax value)
    {
        if (Unwrap(value) is not BinaryExpressionSyntax concatenation || !concatenation.IsKind(SyntaxKind.AddExpression))
        {
            return Literals(value).Select(literal => Run(literal.ValueText, literal));
        }

        var texts = new List<IReadOnlyList<(string Text, SyntaxToken Literal, bool Joined)>>();
        var runs = new List<(string Text, SyntaxToken Literal, bool Joined)>();
        var at = -1;
        (string Text, SyntaxToken Literal, bool Joined)? run = null;
        foreach (var operand in Operands(concatenation))
        {
            if (operand is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            {
                run = run is { } open ? (open.Text + literal.Token.ValueText, open.Literal, true) : (literal.Token.ValueText, literal.Token, true);
                if (at < 0)
                {
                    at = texts.Count;
                }

                continue;
            }

            if (run is { } ended)
            {
                runs.Add(ended);
                run = null;
            }

            texts.AddRange(Literals(operand).Select(text => Run(text.ValueText, text)));
        }

        if (run is { } last)
        {
            runs.Add(last);
        }

        if (runs.Count > 0)
        {
            texts.Insert(at, runs);
        }

        return texts;
    }

    private static IEnumerable<ExpressionSyntax> Operands(ExpressionSyntax expression) =>
        expression is BinaryExpressionSyntax concatenation && concatenation.IsKind(SyntaxKind.AddExpression)
            ? Operands(concatenation.Left).Concat(Operands(concatenation.Right))
            : new[] { expression };

    // @((MarkupString)"<br />") renders its string as HTML, like static markup: check it the same way.
    private static bool IsMarkupString(SemanticModel model, ExpressionSyntax content)
    {
        var type = model.GetTypeInfo(content).Type;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        return type?.ToDisplayString() == "Microsoft.AspNetCore.Components.MarkupString";
    }

    // Element attributes are named by string literals, component parameters by nameof(Component.Parameter);
    // both are constants.
    private static bool IsTextName(SemanticModel model, ImmutableHashSet<string> textAttributes, ExpressionSyntax name) =>
        model.GetConstantValue(name) is { HasValue: true, Value: string value } && textAttributes.Contains(value);

    // Razor renders a generic component through a generated TypeInference helper, so the value is an
    // argument at the call site and the helper passes it on as a parameter. Follow the parameter back to
    // the calls in the same file.
    private static IEnumerable<ExpressionSyntax> CallSiteValues(SemanticModel model, SyntaxNode root, ExpressionSyntax value)
    {
        if (Unwrap(value) is not IdentifierNameSyntax name
            || model.GetSymbolInfo(name).Symbol is not IParameterSymbol { ContainingSymbol: IMethodSymbol helper } parameter
            || helper.ContainingType?.Name != "TypeInference")
        {
            return Enumerable.Empty<ExpressionSyntax>();
        }

        return root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(call => call.ArgumentList.Arguments.Count > parameter.Ordinal
                && model.GetSymbolInfo(call).Symbol is IMethodSymbol target
                && SymbolEqualityComparer.Default.Equals(target.OriginalDefinition, helper.OriginalDefinition))
            .Select(call => call.ArgumentList.Arguments[parameter.Ordinal].Expression);
    }

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => Unwrap(parenthesized.Expression),
        CastExpressionSyntax cast => Unwrap(cast.Expression),
        InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } check when IsTypeCheck(check.Expression)
            => Unwrap(check.ArgumentList.Arguments[0].Expression),
        _ => expression,
    };

    // The string literals an expression can evaluate to, looking through casts, conditionals,
    // concatenation, interpolation (its text and the expressions in its holes) and the compiler's type checks.
    private static IEnumerable<SyntaxToken> Literals(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                yield return literal.Token;
                break;
            case InterpolatedStringExpressionSyntax interpolated:
                foreach (var content in interpolated.Contents)
                {
                    var texts = content switch
                    {
                        InterpolatedStringTextSyntax part => new[] { part.TextToken },
                        InterpolationSyntax hole => Literals(hole.Expression),
                        _ => Enumerable.Empty<SyntaxToken>(),
                    };

                    foreach (var text in texts)
                    {
                        yield return text;
                    }
                }

                break;
            case ParenthesizedExpressionSyntax parenthesized:
                foreach (var text in Literals(parenthesized.Expression))
                {
                    yield return text;
                }

                break;
            case CastExpressionSyntax cast:
                foreach (var text in Literals(cast.Expression))
                {
                    yield return text;
                }

                break;
            case ConditionalExpressionSyntax conditional:
                foreach (var text in Literals(conditional.WhenTrue).Concat(Literals(conditional.WhenFalse)))
                {
                    yield return text;
                }

                break;
            case BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression):
                foreach (var text in Literals(coalesce.Right))
                {
                    yield return text;
                }

                break;
            case BinaryExpressionSyntax concatenation when concatenation.IsKind(SyntaxKind.AddExpression):
                foreach (var text in Literals(concatenation.Left).Concat(Literals(concatenation.Right)))
                {
                    yield return text;
                }

                break;
            case InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } check when IsTypeCheck(check.Expression):
                foreach (var text in Literals(check.ArgumentList.Arguments[0].Expression))
                {
                    yield return text;
                }

                break;
        }
    }

    private static bool IsTypeCheck(ExpressionSyntax expression) =>
        expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "TypeCheck" };

    // Static markup arrives as one HTML string: check its text nodes and visible attributes.
    private static IEnumerable<string> MarkupTexts(string markup, ImmutableHashSet<string> textAttributes)
    {
        var html = ScriptOrStyle.Replace(Comment.Replace(markup, " "), " ");

        foreach (Match tag in Tag.Matches(html))
        {
            foreach (Match attribute in Attribute.Matches(tag.Value))
            {
                if (textAttributes.Contains(attribute.Groups[1].Value))
                {
                    var value = attribute.Groups[2].Success ? attribute.Groups[2].Value : attribute.Groups[3].Value;
                    yield return Decode(value);
                }
            }
        }

        foreach (var text in Tag.Split(html))
        {
            yield return Decode(text);
        }
    }

    // WebUtility knows the HTML 4 names only. A named reference it leaves as written is one of the HTML 5
    // names (&check;, &vellip;), nearly all of them symbols: the name is not text, so it becomes a space.
    private static string Decode(string html) => CharacterReference.Replace(html, reference =>
    {
        var decoded = WebUtility.HtmlDecode(reference.Value);
        return decoded == reference.Value ? " " : decoded;
    });

    private static bool HasLetters(string text, ImmutableArray<string> allowed)
    {
        foreach (var term in allowed)
        {
            text = text.Replace(term, " ");
        }

        return text.Any(char.IsLetter);
    }

    // Points at the literal itself when it is C# written in the .razor file. Other text is searched for in the
    // file, each way it can be written in turn: the first occurrence that is neither C# nor reported already, or
    // the file's start when no way is found there (an entity).
    private static Location Locate(string path, SourceText? source, IEnumerable<string> written, SyntaxToken literal, List<TextSpan> taken)
    {
        if (source is null)
        {
            return Location.Create(path, default, default);
        }

        var content = source.ToString();
        var own = Mapped(literal, path, source);
        foreach (var text in written.Where(text => text.Length > 0).Distinct(StringComparer.Ordinal))
        {
            int start;
            if (own is { } span)
            {
                start = content.IndexOf(text, span.Start, span.Length, StringComparison.Ordinal);
                if (start < 0)
                {
                    continue;
                }
            }
            else
            {
                var first = content.IndexOf(text, StringComparison.Ordinal);
                var free = first;
                while (free >= 0 && taken.Any(reported => reported.OverlapsWith(new TextSpan(free, text.Length))))
                {
                    free = content.IndexOf(text, free + 1, StringComparison.Ordinal);
                }

                start = free >= 0 ? free : first;
                if (start < 0)
                {
                    continue;
                }

                taken.Add(new TextSpan(start, text.Length));
            }

            var found = new TextSpan(start, text.Length);
            return Location.Create(path, found, source.Lines.GetLinePositionSpan(found));
        }

        return own is { } literalSpan
            ? Location.Create(path, literalSpan, source.Lines.GetLinePositionSpan(literalSpan))
            : Location.Create(path, default, default);
    }

    // Where a token is in the .razor file when Razor mapped it there with #line, which it does for C# written in
    // the component. The file must hold the token's text at that place: a #line without columns maps the line only.
    private static TextSpan? Mapped(SyntaxToken token, string path, SourceText source)
    {
        var mapped = token.GetLocation().GetMappedLineSpan();
        if (!mapped.HasMappedPath
            || !SamePath(mapped.Path, path)
            || mapped.StartLinePosition.Line > mapped.EndLinePosition.Line
            || mapped.EndLinePosition.Line >= source.Lines.Count)
        {
            return null;
        }

        var start = source.Lines[mapped.StartLinePosition.Line].Start + mapped.StartLinePosition.Character;
        var end = source.Lines[mapped.EndLinePosition.Line].Start + mapped.EndLinePosition.Character;
        if (start > end || end > source.Length)
        {
            return null;
        }

        var span = TextSpan.FromBounds(start, end);
        return source.ToString(span) == token.Text ? span : null;
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(left.Replace('\\', '/'), right.Replace('\\', '/'), StringComparison.Ordinal);

    private static string Shorten(string text) => text.Length <= 60 ? text : text.Substring(0, 57) + "...";
}
