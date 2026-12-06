using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ssoproxy.Tests;

public class A06OutdatedComponentsTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public void BootstrapStaticAssets_AreUpgradedToSafeVersionWithoutLegacyFiles()
    {
        var bootstrapRoot = Path.Combine(RepoRoot, "ssoproxy", "wwwroot", "lib", "bootstrap");
        var cssPath = Path.Combine(bootstrapRoot, "dist", "css", "bootstrap.min.css");
        var jsPath = Path.Combine(bootstrapRoot, "dist", "js", "bootstrap.bundle.min.js");

        Assert.True(File.Exists(cssPath));
        Assert.True(File.Exists(jsPath));

        var cssVersion = ExtractVersion(File.ReadAllText(cssPath), @"Bootstrap\s+v(\d+\.\d+\.\d+)");
        var jsVersion = ExtractVersion(File.ReadAllText(jsPath), @"Bootstrap\s+v(\d+\.\d+\.\d+)");

        Assert.True(cssVersion >= new Version(5, 3, 3), $"Expected Bootstrap CSS >= 5.3.3, actual: {cssVersion}");
        Assert.True(jsVersion >= new Version(5, 3, 3), $"Expected Bootstrap JS >= 5.3.3, actual: {jsVersion}");

        var allFiles = Directory.GetFiles(bootstrapRoot, "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(allFiles, file =>
            File.ReadAllText(file).Contains("Bootstrap v5.1.", StringComparison.Ordinal) ||
            File.ReadAllText(file).Contains("Bootstrap  v5.1.", StringComparison.Ordinal));
    }

    [Fact]
    public void JqueryStaticAsset_IsUpgradedTo371OrAboveWithoutLegacyFiles()
    {
        var jqueryRoot = Path.Combine(RepoRoot, "ssoproxy", "wwwroot", "lib", "jquery");
        var jsPath = Path.Combine(jqueryRoot, "dist", "jquery.min.js");

        Assert.True(File.Exists(jsPath));

        var jsVersion = ExtractVersion(File.ReadAllText(jsPath), @"jQuery\s+v(\d+\.\d+\.\d+)");
        Assert.True(jsVersion >= new Version(3, 7, 1), $"Expected jQuery >= 3.7.1, actual: {jsVersion}");

        var allFiles = Directory.GetFiles(jqueryRoot, "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(allFiles, file =>
            File.ReadAllText(file).Contains("jQuery v3.6.", StringComparison.Ordinal));
    }

    [Fact]
    public void NuGetPackageReferences_AreUpgradedToTargetSafeVersions()
    {
        var ssoproxyPackages = ReadPackageVersions(Path.Combine(RepoRoot, "ssoproxy", "ssoproxy.csproj"));
        Assert.True(ssoproxyPackages["Yarp.ReverseProxy"] >= new Version(2, 3, 0));
        Assert.True(ssoproxyPackages["StackExchange.Redis"] >= new Version(3, 5, 0));
        Assert.True(ssoproxyPackages["Microsoft.Data.SqlClient"] >= new Version(8, 0, 0));
        Assert.True(ssoproxyPackages["NLog.Web.AspNetCore"] >= new Version(6, 3, 0));
        Assert.True(ssoproxyPackages["NLog.Extensions.Logging"] >= new Version(6, 3, 0));

        var gdPackages = ReadPackageVersions(Path.Combine(RepoRoot, "gd", "gd.csproj"));
        Assert.True(gdPackages["NLog"] >= new Version(6, 2, 2));

        var mgrPackages = ReadPackageVersions(Path.Combine(RepoRoot, "ssoproxymgr", "ssoproxymgr.csproj"));
        Assert.True(mgrPackages["Microsoft.Data.SqlClient"] >= new Version(8, 0, 0));
        Assert.True(mgrPackages["NLog.Web.AspNetCore"] >= new Version(6, 3, 0));
    }

    private static Version ExtractVersion(string content, string pattern)
    {
        var match = Regex.Match(content, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, $"Could not extract version with pattern: {pattern}");
        return Version.Parse(match.Groups[1].Value);
    }

    private static Dictionary<string, Version> ReadPackageVersions(string csprojPath)
    {
        var doc = XDocument.Load(csprojPath);
        return doc.Descendants("PackageReference")
            .Where(e => e.Attribute("Include") is not null && e.Attribute("Version") is not null)
            .ToDictionary(
                e => e.Attribute("Include")!.Value,
                e => Version.Parse(e.Attribute("Version")!.Value),
                StringComparer.OrdinalIgnoreCase);
    }
}
