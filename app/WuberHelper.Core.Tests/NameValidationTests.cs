using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class NameValidationTests
{
    [Theory]
    [InlineData("Mia Farwalker")]
    [InlineData("O'Connor Shadow-Vale")]
    [InlineData("Élodie Brûlé")]
    public void ValidNames_Pass(string name)
    {
        Assert.True(NameValidator.IsValidName(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mia")]
    [InlineData("Mia Far Walker")]
    [InlineData("Mia|Far")]
    [InlineData("Evil\" Name")]
    [InlineData("Mia\\Far")]
    [InlineData("Mia Farwalker\n")]
    [InlineData("Abcdefghijklmnopqrstu Abcdefghijklmnopqrs")] // 41 chars
    public void InvalidNames_Fail(string? name)
    {
        Assert.False(NameValidator.IsValidName(name));
    }
}
