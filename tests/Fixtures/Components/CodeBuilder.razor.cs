using Microsoft.AspNetCore.Components;

namespace Components;

// A hand-written part of a component is C#, which the rule does not check.
public partial class CodeBuilder
{
    private const string Tip = "Code-behind tip";

    private RenderFragment Behind => b => b.AddContent(0, "Code-behind words");
}
