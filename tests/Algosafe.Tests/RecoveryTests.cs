using Algosafe.Core.Recovery;

namespace Algosafe.Tests;

public class RecoveryTests
{
    [Fact]
    public void CodeHas48DigitsIn8Groups()
    {
        var code = TestData.Recovery.Code;
        Assert.Equal(8, code.Split('-').Length);
        Assert.Equal(48, code.Count(char.IsAsciiDigit));
    }

    [Fact]
    public void CorrectCodeOpensKeyEvenWithSpaces()
    {
        var (pub, priv, code) = TestData.Recovery;
        using var rsa = RecoveryKeys.Open(priv, code.Replace("-", " "));
        var envelope = RecoveryKeys.Wrap(pub.PublicKey, [7, 7, 7]);
        Assert.Equal([7, 7, 7], RecoveryKeys.Unwrap(rsa, envelope));
    }

    [Fact]
    public void WrongCodeIsRefused()
    {
        var (_, priv, code) = TestData.Recovery;
        var wrong = (code[0] == '0' ? "1" : "0") + code[1..];
        Assert.Throws<UnauthorizedAccessException>(() => RecoveryKeys.Open(priv, wrong));
        Assert.Throws<UnauthorizedAccessException>(() => RecoveryKeys.Open(priv, "123"));
    }
}
