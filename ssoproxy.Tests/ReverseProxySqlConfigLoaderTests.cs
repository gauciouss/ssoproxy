using ssoproxy.Repository.Proxy;
using Xunit;
using Yarp.ReverseProxy.Configuration;

namespace ssoproxy.Tests;

public class ReverseProxySqlConfigLoaderTests
{
    [Fact]
    public void BuildConfig_ShouldCreateMatchingRouteAndCluster()
    {
        var routes = new[]
        {
            new ReverseProxyRouteRecord("test1-route", "target-web1", 100, "/{**catch-all}", "test1.gd.com", true)
        };

        var destinationRecords = new[]
        {
            new ReverseProxyDestinationRecord("target-web1", "destination1", "http://sso-poc-target-web1/", true)
        };

        var config = ReverseProxySqlConfigLoader.BuildConfig(routes, destinationRecords);

        Assert.Single(config.Routes);
        Assert.Equal("test1-route", config.Routes[0].RouteId);
        Assert.Equal("target-web1", config.Routes[0].ClusterId);
        Assert.Equal("/{**catch-all}", config.Routes[0].Match.Path);

        var hosts = Assert.IsAssignableFrom<IEnumerable<string>>(config.Routes[0].Match.Hosts);
        Assert.Contains("test1.gd.com", hosts);

        Assert.Single(config.Clusters);
        Assert.Equal("target-web1", config.Clusters.First().Key);

        Assert.True(config.Clusters.TryGetValue("target-web1", out var cluster));
        Assert.NotNull(cluster);
        var clusterDestinations = cluster?.Destinations;
        Assert.NotNull(clusterDestinations);
        if (clusterDestinations is null)
        {
            return;
        }

        Assert.True(clusterDestinations.TryGetValue("destination1", out var destination));
        Assert.NotNull(destination);
        if (destination is null)
        {
            return;
        }

        Assert.Equal("http://sso-poc-target-web1/", destination.Address);
        Assert.NotNull(config.Routes[0].Metadata);
        Assert.Equal("True", config.Routes[0].Metadata![ReverseProxySqlConfigLoader.RequireTokenMetadataKey]);
        Assert.False(config.Routes[0].Metadata!.ContainsKey(ReverseProxySqlConfigLoader.BypassPathPatternsMetadataKey));
    }

    [Fact]
    public void BuildConfig_ShouldPopulateRequireTokenAndBypassPathPatternsMetadata()
    {
        var routes = new[]
        {
            new ReverseProxyRouteRecord(
                "public-route",
                "target-web1",
                50,
                "/{**catch-all}",
                "public.gd.com",
                true,
                RequireToken: false,
                BypassPathPatterns: "^/public/.*$\n^/health$")
        };

        var destinationRecords = new[]
        {
            new ReverseProxyDestinationRecord("target-web1", "destination1", "http://sso-poc-target-web1/", true)
        };

        var config = ReverseProxySqlConfigLoader.BuildConfig(routes, destinationRecords);

        var metadata = Assert.Single(config.Routes).Metadata;
        Assert.NotNull(metadata);
        Assert.Equal("False", metadata![ReverseProxySqlConfigLoader.RequireTokenMetadataKey]);
        Assert.Equal("^/public/.*$\n^/health$", metadata[ReverseProxySqlConfigLoader.BypassPathPatternsMetadataKey]);
    }
}
