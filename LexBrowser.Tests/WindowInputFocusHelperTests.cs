using System;
using System.Threading;
using System.Windows.Controls;
using LexBrowser.UI;
using Xunit;

namespace LexBrowser.Tests;

public class WindowInputFocusHelperTests
{
    [Theory]
    [InlineData(false, true, true, false, false, true)]
    [InlineData(true, true, true, false, false, false)]
    [InlineData(false, false, true, false, false, false)]
    [InlineData(false, true, false, false, false, false)]
    [InlineData(false, true, true, true, false, false)]
    [InlineData(false, true, true, false, true, false)]
    public void ShouldRedirectFocusToOverlayPin_EvaluatesAllConditions(
        bool isClosing,
        bool isOverlayVisible,
        bool isPinPanelVisible,
        bool isPanelKeyboardFocusWithin,
        bool isPinInputKeyboardFocused,
        bool expected)
    {
        bool actual = WindowInputFocusHelper.ShouldRedirectFocusToOverlayPin(
            isClosing,
            isOverlayVisible,
            isPinPanelVisible,
            isPanelKeyboardFocusWithin,
            isPinInputKeyboardFocused);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FocusInputControl_NullOrInvisibleControl_ReturnsFalseSafely()
    {
        Exception? threadEx = null;
        bool nullWinResult = true;
        bool invisibleResult = true;

        var sta = new Thread(() =>
        {
            try
            {
                var pwd = new PasswordBox();
                nullWinResult = WindowInputFocusHelper.FocusInputControl(null, pwd);
                invisibleResult = WindowInputFocusHelper.FocusInputControl(new System.Windows.Window(), pwd, activateWindow: false);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(threadEx);
        Assert.False(nullWinResult);
        Assert.False(invisibleResult);
    }
}
