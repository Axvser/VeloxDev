using System.Text;
using System.Text.Json;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

/// <summary>Creates the smallest valid archive and its sidecar manifest.</summary>
internal static class InitCommand
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    public static int Run(CliOptions options)
    {
        var archive = Path.GetFullPath(options.Archive!);
        var manifest = string.IsNullOrWhiteSpace(options.Manifest)
            ? archive + WorkflowArchive.ManifestSuffix
            : Path.GetFullPath(options.Manifest);

        if (!options.Force && (File.Exists(archive) || File.Exists(manifest)))
            throw new CliUsageException(
                $"Archive or manifest already exists ({archive}). Pass --force to replace them.");

        var archiveDirectory = Path.GetDirectoryName(archive);
        if (!string.IsNullOrEmpty(archiveDirectory)) Directory.CreateDirectory(archiveDirectory);
        var manifestDirectory = Path.GetDirectoryName(manifest);
        if (!string.IsNullOrEmpty(manifestDirectory)) Directory.CreateDirectory(manifestDirectory);

        var tree = new TreeDefaultViewModel();
        File.WriteAllText(archive, tree.Serialize(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var payload = new Dictionary<string, object?>
        {
            ["assemblies"] = Array.Empty<string>(),
            ["allowExecution"] = false,
        };
        if (!string.IsNullOrWhiteSpace(options.RootType))
            payload["rootType"] = options.RootType;
        File.WriteAllText(
            manifest,
            JsonSerializer.Serialize(payload, IndentedJsonOptions),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Console.Out.WriteLine(JsonSerializer.Serialize(new
        {
            status = "ok",
            archive,
            manifest,
            rootType = options.RootType ?? typeof(TreeDefaultViewModel).FullName,
        }));
        return 0;
    }
}
