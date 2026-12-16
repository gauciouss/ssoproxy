using System.Globalization;
using captchaservice.Models;
using captchaservice.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace captchaservice.Tests;

public sealed class ChallengeContentGeneratorTests
{
    private readonly ChallengeContentGenerator _generator = new();

    [Theory]
    [InlineData(2, 4)]
    [InlineData(4, 4)]
    [InlineData(6, 6)]
    [InlineData(12, 8)]
    public void TC05_GenerateAlphanumeric_ClampsLengthAndUsesSafeAlphabet(int requestedLength, int expectedLength)
    {
        var disallowedChars = new[] { '0', 'O', '1', 'I', 'l' };

        for (var i = 0; i < 200; i++)
        {
            var content = _generator.Generate(ChallengeType.Alphanumeric, requestedLength);

            Assert.Equal(ChallengeType.Alphanumeric, content.ChallengeType);
            Assert.Equal(expectedLength, content.DisplayText.Length);
            Assert.Equal(content.DisplayText, content.NormalizedAnswer);

            foreach (var ch in content.DisplayText)
            {
                Assert.Contains(ch, ChallengeContentGenerator.AllowedAlphanumericChars);
                Assert.DoesNotContain(ch, disallowedChars);
            }
        }
    }

    [Fact]
    public void TC06_GenerateMath_ProducesValidExpressionWithNonNegativeIntegerAnswer()
    {
        for (var i = 0; i < 200; i++)
        {
            var content = _generator.Generate(ChallengeType.Math, 4);

            Assert.Equal(ChallengeType.Math, content.ChallengeType);
            Assert.EndsWith("=?", content.DisplayText, StringComparison.Ordinal);

            var expr = content.DisplayText[..^2];
            var opIndex = expr.IndexOfAny(['+', '-']);
            Assert.True(opIndex > 0, $"Invalid math expression: {content.DisplayText}");

            var op = expr[opIndex];
            var left = int.Parse(expr[..opIndex], CultureInfo.InvariantCulture);
            var right = int.Parse(expr[(opIndex + 1)..], CultureInfo.InvariantCulture);
            var expected = op == '+' ? left + right : left - right;

            Assert.True(expected >= 0, $"Expected non-negative answer for {content.DisplayText}");
            Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), content.NormalizedAnswer);
        }
    }

    [Fact]
    public void TestingEnvironment_WithFixedCode_ReturnsDeterministicFixedCode()
    {
        var env = new StubHostEnvironment("Testing");
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaptchaService:Testing:FixedCode"] = "2468"
            })
            .Build();

        var generator = new ChallengeContentGenerator(env, config);

        for (var i = 0; i < 10; i++)
        {
            var content = generator.Generate(ChallengeType.Alphanumeric, 4);
            Assert.Equal(ChallengeType.Alphanumeric, content.ChallengeType);
            Assert.Equal("2468", content.DisplayText);
            Assert.Equal("2468", content.NormalizedAnswer);
        }
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public void NonTestingEnvironment_IgnoresFixedCode(string environmentName)
    {
        var env = new StubHostEnvironment(environmentName);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaptchaService:Testing:FixedCode"] = "2468"
            })
            .Build();

        var generator = new ChallengeContentGenerator(env, config);
        var generated = Enumerable.Range(0, 20)
            .Select(_ => generator.Generate(ChallengeType.Alphanumeric, 4).NormalizedAnswer)
            .ToList();

        Assert.Contains(generated, code => !string.Equals(code, "2468", StringComparison.Ordinal));
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public StubHostEnvironment(string environmentName)
        {
            EnvironmentName = environmentName;
        }

        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "captchaservice.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
