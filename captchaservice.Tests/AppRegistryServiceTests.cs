using captchaservice.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace captchaservice.Tests;

public sealed class AppRegistryServiceTests
{
    [Fact]
    public void TC19_GetAllowedOrigins_IncludesOnlyEnabledAppsAndDeduplicates()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaptchaService:Apps:0:AppId"] = "ssoproxy",
                ["CaptchaService:Apps:0:Enabled"] = "true",
                ["CaptchaService:Apps:0:AllowedOrigins:0"] = "http://test1.gd.com/",
                ["CaptchaService:Apps:0:AllowedOrigins:1"] = "http://test2.gd.com",
                ["CaptchaService:Apps:1:AppId"] = "portal",
                ["CaptchaService:Apps:1:Enabled"] = "true",
                ["CaptchaService:Apps:1:AllowedOrigins:0"] = "http://test1.gd.com",
                ["CaptchaService:Apps:1:AllowedOrigins:1"] = "https://portal.gd.com",
                ["CaptchaService:Apps:2:AppId"] = "disabledapp",
                ["CaptchaService:Apps:2:Enabled"] = "false",
                ["CaptchaService:Apps:2:AllowedOrigins:0"] = "https://disabled.gd.com"
            })
            .Build();

        var registry = new AppRegistryService(config);

        var origins = registry.GetAllowedOrigins();

        Assert.Equal(3, origins.Count);
        Assert.Contains("http://test1.gd.com", origins);
        Assert.Contains("http://test2.gd.com", origins);
        Assert.Contains("https://portal.gd.com", origins);
        Assert.DoesNotContain("https://disabled.gd.com", origins);
    }
}
