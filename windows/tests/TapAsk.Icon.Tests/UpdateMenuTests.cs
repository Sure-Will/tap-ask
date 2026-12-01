using TapAsk;
using Xunit;

namespace TapAsk.WindowsTests;

public class UpdateMenuTests
{
    [Theory]
    [InlineData((int)UpdateState.Idle, false, false, false, "检查更新…", true, true)]
    [InlineData((int)UpdateState.Checking, false, false, false, "正在检查更新…", false, true)]
    [InlineData((int)UpdateState.Downloading, false, false, true, "正在下载更新…", false, true)]
    [InlineData((int)UpdateState.UpToDate, false, false, true, "已是最新版本（再次检查）", true, true)]
    [InlineData((int)UpdateState.Failed, false, false, true, "检查或下载失败（点击重试）", true, true)]
    [InlineData((int)UpdateState.Unavailable, false, false, true, "源码版不支持自动更新", false, true)]
    [InlineData((int)UpdateState.Ready, true, false, true, "更新已下载，立即安装并重启", true, false)]
    [InlineData((int)UpdateState.Ready, true, true, true, "检查更新…", true, true)]
    [InlineData((int)UpdateState.Ready, false, false, true, "更新已下载", false, true)]
    [InlineData((int)UpdateState.UpToDate, false, false, false, "检查更新…", true, true)]
    public void MenuItemReflectsTheUpdateState(int rawState, bool ready, bool installPresent, bool showResult,
                                               string title, bool enabled, bool keepOpen)
    {
        int checks = 0, installs = 0;
        var item = MainForm.UpdateMenuItem((UpdateState)rawState, ready, installPresent, showResult, () => checks++, () => installs++);
        Assert.Equal(title, item.Title);
        Assert.Equal(enabled, item.Enabled);
        Assert.Equal(keepOpen, item.KeepOpen);
        item.OnClick?.Invoke();
        Assert.Equal(enabled && keepOpen ? 1 : 0, checks);
        Assert.Equal(enabled && !keepOpen ? 1 : 0, installs);
    }
}
