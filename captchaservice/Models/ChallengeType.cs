using System.Text.Json.Serialization;

namespace captchaservice.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChallengeType
{
    Alphanumeric = 0,
    Math = 1
}
