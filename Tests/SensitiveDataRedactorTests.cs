using FamilyLaptopManager.Shared.Logging;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class SensitiveDataRedactorTests
{
    [Fact]
    public void Redact_HidesBearerTokens()
    {
        var input = "Authorization: Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.abc.def";
        var output = SensitiveDataRedactor.Redact(input);

        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9", output);
        Assert.Contains("Bearer [REDACTED]", output);
    }

    [Fact]
    public void Redact_HidesPasswordsAndPairingCodes()
    {
        var input = "Request failed password=SuperSecret123 pairing_code=482910 token=\"xyz999\"";
        var output = SensitiveDataRedactor.Redact(input);

        Assert.DoesNotContain("SuperSecret123", output);
        Assert.DoesNotContain("482910", output);
        Assert.DoesNotContain("xyz999", output);
        Assert.Contains("password=[REDACTED]", output);
        Assert.Contains("pairing_code=[REDACTED]", output);
        Assert.Contains("token=[REDACTED]", output);
    }
}
