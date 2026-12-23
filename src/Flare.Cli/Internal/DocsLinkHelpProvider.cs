using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;

namespace Flare.Cli.Internal;

/// <summary>
/// Spectre's default help, plus a closing line that points at the docs site: the CLI page for
/// <c>flare --help</c>, the generated per-command help page for a command's own <c>--help</c>.
/// </summary>
internal sealed class DocsLinkHelpProvider(ICommandAppSettings settings) : HelpProvider(settings)
{
    internal const string DocsSiteUrl = "https://aminparsa18.github.io/Flare.Net/";

    public override IEnumerable<IRenderable> GetFooter(ICommandModel model, ICommandInfo? command)
    {
        var page = command is null ? "reference/cli-commands.html" : "reference/cli-help.html";
        return
        [
            .. base.GetFooter(model, command),
            new Markup($"{Environment.NewLine}Docs: [link]{DocsSiteUrl}{page}[/]{Environment.NewLine}"),
        ];
    }
}
