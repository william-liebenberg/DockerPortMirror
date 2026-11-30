using System.CommandLine;
using DockerPortMirror.Diagnostics;

namespace DockerPortMirror.Cli;

/// <summary>The command-line interface: options, help, <c>--version</c> and validation.</summary>
internal static class MirrorCommand
{
    /// <summary>
    /// The Generic Host handles Ctrl+C and SIGTERM itself and shuts down gracefully, so System.CommandLine must not.
    /// </summary>
    public static InvocationConfiguration InvocationConfiguration => new() { ProcessTerminationTimeout = null };

    public static RootCommand Create(Func<MirrorCommandLine, CancellationToken, Task<int>> run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var context = new Option<string?>("--context")
        {
            Description = "Docker context to mirror. Default: the current context (docker context show).",
            HelpName = "name",
        };
        var sshTarget = new Option<string?>("--ssh-target")
        {
            Description = "SSH host alias, user@host or ssh://user@host:port. Default: derived from the context's ssh:// endpoint.",
            HelpName = "target",
        };
        var bind = new Option<string?>("--bind")
        {
            Description = $"Local bind address. Default: {MirrorOptions.DefaultBindAddress}.",
            HelpName = "address",
        };
        bind.AcceptOnlyFromAmong([.. MirrorOptions.AllowedBindAddresses]);
        var poll = new Option<int?>("--poll")
        {
            Description = $"Docker polling interval in seconds. Default: {MirrorOptions.DefaultPollSeconds}.",
            HelpName = "seconds",
        };
        poll.Validators.Add(result =>
        {
            // Read the token: GetValueOrDefault throws when the value is not a number, which the parser already reports.
            if (result.Tokens is [var token]
                && int.TryParse(token.Value, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                && MirrorOptionsValidator.ValidatePoll(seconds) is { } error)
            {
                result.AddError(error);
            }
        });
        var map = new Option<string[]>("--map")
        {
            Description = "Mirror a published remote host port on a different local port. Repeat for each mapping.",
            HelpName = "remote:local",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        map.Validators.Add(result =>
        {
            if (result.Tokens.Count != result.IdentifierTokenCount)
                result.AddError("Each --map requires one <remote>:<local> value.");

            var seen = new HashSet<int>();
            foreach (var token in result.Tokens)
            {
                if (token.Value.Split(':') is not [var remote, var local]
                    || !PortMapping.TryParsePort(remote, out var remotePort)
                    || !PortMapping.TryParsePort(local, out _))
                {
                    result.AddError($"Invalid --map value '{token.Value}': expected <remote>:<local> using {PortMapping.PortSyntax}.");
                }
                else if (!seen.Add(remotePort))
                {
                    result.AddError($"Remote port {remote} is specified more than once with --map.");
                }
            }
        });
        var verbose = new Option<bool>("--verbose", "-v")
        {
            Description = "Show SSH and Docker diagnostics, and stack traces of unexpected errors.",
        };
        var noDashboard = new Option<bool>("--no-dashboard")
        {
            Description = "Print one line per event instead of the live dashboard. Automatic when output is redirected.",
        };
        var config = new Option<FileInfo>("--config")
        {
            Description = "Configuration file (JSON). Default: config.json in the user configuration folder, when it exists.",
            HelpName = "path",
        };
        config.AcceptExistingOnly();
        var theme = new Option<FileInfo>("--theme")
        {
            Description = "Dashboard theme file (JSON). Default: the built-in neon palette.",
            HelpName = "path",
        };
        theme.AcceptExistingOnly();
        var generateTheme = new Option<bool>("--generate-theme")
        {
            Description = "Write the default palette to theme.json in the current directory and exit without mirroring. Never overwrites an existing file.",
        };

        var root = new RootCommand(
            $"{AppInfo.Name} mirrors the TCP ports published on a remote Docker host (reached through an SSH Docker context) " +
            "to this machine's localhost, with one OpenSSH local forward per port.")
        {
            context,
            sshTarget,
            bind,
            poll,
            map,
            verbose,
            noDashboard,
            config,
            theme,
            generateTheme,
        };
        root.Validators.Add(result =>
        {
            if (result.GetResult(generateTheme) is { Implicit: false } && result.GetResult(theme) is not null)
                result.AddError("--generate-theme cannot be combined with --theme.");
        });

        root.SetAction((parseResult, cancellationToken) => run(
            new MirrorCommandLine(
                parseResult.GetValue(context),
                parseResult.GetValue(sshTarget),
                parseResult.GetValue(bind),
                parseResult.GetValue(poll),
                parseResult.GetValue(verbose),
                parseResult.GetValue(config),
                parseResult.GetValue(noDashboard),
                parseResult.GetValue(theme),
                parseResult.GetValue(generateTheme),
                parseResult.GetResult(map) is null ? null : parseResult.GetValue(map)),
            cancellationToken));

        return root;
    }
}
