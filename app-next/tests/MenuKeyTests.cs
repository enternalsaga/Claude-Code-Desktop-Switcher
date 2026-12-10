using System.Windows.Forms;

namespace Switcher.Tests;

/// <summary>Alt is a drag modifier in the page (UI-14): on its own it must not move the keyboard to the window menu.</summary>
public class MenuKeyTests
{
    private const int SysCommand = 0x0112, KeyMenu = 0xF100, Close = 0xF060;

    [Theory]
    [InlineData(SysCommand, KeyMenu, 0, true)] // Alt or F10 alone
    [InlineData(SysCommand, KeyMenu | 1, 0, true)] // Windows uses the low bits of the command
    [InlineData(SysCommand, KeyMenu, ' ', false)] // Alt+Space still opens the window menu
    [InlineData(SysCommand, Close, 0, false)]
    [InlineData(0x0100, KeyMenu, 0, false)]
    public void OnlyABareMenuKeyIsSwallowed(int msg, int wParam, int lParam, bool swallowed)
    {
        var message = Message.Create(0, msg, wParam, lParam);
        Assert.Equal(swallowed, MainForm.IsBareMenuKey(message));
    }
}
