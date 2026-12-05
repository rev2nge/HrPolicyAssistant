using HrPolicyAssistant.Core.Privacy;

namespace HrPolicyAssistant.Tests;

public class PiiRedactorTests
{
    private readonly RegexPiiRedactor _redactor = new(new PiiRedactionOptions { Allowlist = ["hr@northwind-labs.example"] });

    [Theory]
    [InlineData("Write to ivan.petrov@gmail.com please", "Write to [EMAIL] please", "EMAIL")]
    [InlineData("Call me at +373 69 123 456", "Call me at [PHONE]", "PHONE")]
    [InlineData("My card 4111 1111 1111 1111 was charged", "My card [CARD] was charged", "CARD")]
    [InlineData("IBAN MD24AG000225100013104168", "IBAN [IBAN]", "IBAN")]
    [InlineData("IDNP 2002004012345", "IDNP [NATIONAL_ID]", "NATIONAL_ID")]
    public void Masks_known_pii(string input, string expected, string label)
    {
        var result = _redactor.Redact(input);

        Assert.Equal(expected, result.Text);
        Assert.Equal(1, result.Counts[label]);
    }

    [Theory]
    [InlineData("Leave from 2026-07-01 to 2026-07-14")]
    [InlineData("Hotel limit is 140 EUR per night, 24 working days per year")]
    [InlineData("Policy HR-POL-01 version 3.2, effective 01.01.2026")]
    [InlineData("Contact hr@northwind-labs.example for questions")]
    public void Leaves_policy_text_untouched(string input)
    {
        var result = _redactor.Redact(input);

        Assert.Equal(input, result.Text);
        Assert.False(result.HasRedactions);
    }

    [Fact]
    public void Card_check_uses_luhn()
    {
        Assert.True(RegexPiiRedactor.PassesLuhn("4111111111111111"));
        Assert.False(RegexPiiRedactor.PassesLuhn("4111111111111112"));
    }

    [Fact]
    public void Pseudonymizer_is_stable_and_tenant_scoped()
    {
        var key = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        var p = new HmacPseudonymizer(key);

        Assert.Equal(p.Hash("t1", "user"), p.Hash("t1", "user"));
        Assert.NotEqual(p.Hash("t1", "user"), p.Hash("t2", "user"));
        Assert.Equal(32, p.Hash("t1", "user").Length);
    }

    [Fact]
    public void Pseudonymizer_rejects_short_keys()
    {
        Assert.Throws<InvalidOperationException>(() => new HmacPseudonymizer(Convert.ToBase64String(new byte[8])));
    }
}
