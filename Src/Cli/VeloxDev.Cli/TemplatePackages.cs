namespace VeloxDev.Cli;

// 模板包清单是静态的：新增适配器时同步这里，templates 命令不靠 NuGet 搜索猜包名。
internal sealed record TemplatePackage(string Platform, string PackageId, string ShortNamePrefix);

internal static class TemplatePackages
{
    public static IReadOnlyList<TemplatePackage> All { get; } =
    [
        new("wpf", "VeloxDev.WPF.Templates", "wpf-v-"),
        new("avalonia", "VeloxDev.Avalonia.Templates", "ava-v-"),
        new("winui", "VeloxDev.WinUI.Templates", "winui-v-"),
        new("maui", "VeloxDev.MAUI.Templates", "maui-v-"),
        new("winforms", "VeloxDev.WinForms.Templates", "winforms-v-"),
        new("razor", "VeloxDev.Razor.Templates", "razor-v-"),
        new("jalium", "VeloxDev.Jalium.Templates", "jalium-v-"),
    ];

    public static TemplatePackage? FindPlatform(string platform)
        => All.FirstOrDefault(package =>
            string.Equals(package.Platform, platform, StringComparison.OrdinalIgnoreCase));

    public static TemplatePackage? FindPackageId(string packageId)
        => All.FirstOrDefault(package =>
            string.Equals(package.PackageId, packageId, StringComparison.OrdinalIgnoreCase));

    public static TemplatePackage? FindShortName(string shortName)
        => All.FirstOrDefault(package =>
            shortName.StartsWith(package.ShortNamePrefix, StringComparison.OrdinalIgnoreCase));
}
