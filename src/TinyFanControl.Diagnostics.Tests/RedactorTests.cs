using Xunit;

namespace TinyFanControl.Diagnostics.Tests;

public sealed class RedactorTests
{
    private readonly Redactor redactor = new(["Nitro"], "TESTERS-PC");

    [Theory]
    [InlineData(@"C:\Users\Nitro\Desktop", @"C:\Users\<user>\Desktop")]
    [InlineData(@"c:\users\nitro", @"c:\users\<user>")]
    [InlineData(@"""C:\\Users\\Nitro\\x""", @"""C:\\Users\\<user>\\x""")]
    [InlineData(@"TESTERS-PC\Nitro", @"<computer>\<user>")]
    [InlineData("On testers-pc.", "On <computer>.")]
    [InlineData("User S-1-5-21-1-2-3-1001 asked.", "User <account> asked.")]
    public void TakesOutWhoTheUserIs(string text, string expected) => Assert.Equal(expected, redactor.Redact(text));

    [Theory]
    [InlineData(@"C:\Users\tester.CONTOSO\Desktop", @"C:\Users\<user>\Desktop")]
    [InlineData(@"CONTOSO\tester", @"CONTOSO\<user>")]
    public void TakesOutTheProfilesFolderAndTheNameTheUserSignsInWith(string text, string expected) =>
        Assert.Equal(expected, new Redactor(["tester", "tester.CONTOSO"], "TESTERS-PC").Redact(text));

    [Fact]
    public void LeavesTheTextAloneWithoutAUserName() =>
        Assert.Equal(@"C:\\Windows\\x", new Redactor(["", ""], "TESTERS-PC").Redact(@"C:\\Windows\\x"));

    [Theory]
    [InlineData("Machine: Acer, Nitro AN515-58")]
    [InlineData(@"C:\NitroSense\fan.exe")]
    [InlineData("Account S-1-5-18")]
    [InlineData("lhm:/lpc/nct6798d/0/fan/0")]
    public void LeavesTheRest(string text) => Assert.Equal(text, redactor.Redact(text));
}
