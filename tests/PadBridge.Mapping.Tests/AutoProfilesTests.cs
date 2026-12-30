using PadBridge.Core.Mapping;
using PadBridge.Mapping;
using Xunit;

namespace PadBridge.Mapping.Tests;

public class AutoProfilesTests
{
    private static readonly Profile Desktop = new() { Name = "Desktop" };
    private static readonly Profile Switch = new() { Name = "Switch", Apps = { "Cemu.exe", "C:\\Jogos\\Ryujinx\\Ryujinx.EXE" } };
    private static readonly Profile[] All = { Desktop, Switch };

    [Theory]
    [InlineData("cemu.exe")]
    [InlineData("CEMU.EXE")]
    [InlineData("ryujinx.exe")]
    public void Listed_app_activates_its_profile(string exe) =>
        Assert.Same(Switch, AutoProfiles.Resolve(All, exe, Desktop));

    [Fact]
    public void Other_app_returns_to_manual_profile() =>
        Assert.Same(Desktop, AutoProfiles.Resolve(All, "chrome.exe", Desktop));

    [Theory]
    [InlineData("Cemu", "cemu.exe")]
    [InlineData("\"D:\\Games\\Dolphin.exe\"", "dolphin.exe")]
    [InlineData("  notepad.EXE ", "notepad.exe")]
    public void Names_are_normalized(string input, string expected) =>
        Assert.Equal(expected, AutoProfiles.Normalize(input));
}
