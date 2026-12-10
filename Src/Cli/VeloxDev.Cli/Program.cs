using VeloxDev.Cli;

// Without this, Windows consoles render non-ASCII log lines and help text in the active code page. The MCP
// transport is UTF-8 on the wire; the writer's encoding is only relevant to Console.Out, which MCP mode does
// not use for protocol messages.
Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

try
{
    if (args.Length == 0)
    {
        Console.Out.WriteLine(CliOptions.Usage);
        return 0;
    }

    if (args[0] is "--help" or "-h" or "help")
    {
        Console.Out.WriteLine(CliOptions.Usage);
        return 0;
    }

    if (args[0] is "--version" or "-v" or "version")
    {
        Console.Out.WriteLine(CliVersion.Information);
        return 0;
    }

    switch (args[0])
    {
        case "taskworker":
            return await TaskWorkerHost.RunAsync(args[1..], CancellationToken.None);

        case "task":
            return TaskCli.Run(args[1..]);

        case "mcp":
            if (args.Any(argument => argument is "--help" or "-h"))
            {
                Console.Out.WriteLine(CliOptions.Usage);
                return 0;
            }

            if (args.Any(argument => argument is "--version" or "-v"))
            {
                Console.Out.WriteLine(CliVersion.Information);
                return 0;
            }

            var taskOptions = TaskRuntimeOptions.Parse(args[1..]);
            await TaskMcpHost.RunAsync(taskOptions);
            return 0;

        case "run":
            return await TaskCli.RunTaskAsync(args[1..], CancellationToken.None);

        case "doctor":
            return TaskDoctor.Run(args[1..]);

        case "update":
            return await UpdateCommand.RunAsync(args[1..], CancellationToken.None);

        case "skills":
            return await SkillsCommand.RunAsync(args[1..], CancellationToken.None);

        case "templates":
            return await TemplatesCommand.RunAsync(args[1..], CancellationToken.None);

        default:
            Console.Error.WriteLine($"Unknown command '{args[0]}'.");
            Console.Error.WriteLine();
            Console.Error.WriteLine(CliOptions.Usage);
            return 2;
    }
}
catch (CliUsageException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(CliOptions.Usage);
    return 2;
}
catch (Exception ex)
{
    CliLog.Error("cli.failed", ex.Message, ("cause", ex.InnerException?.Message));
    return 1;
}
