using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Wsm.Localization;
using Xunit;

namespace Wsm.Tests.Localization;

/// <summary>
/// Covers the embedded JSON localization resource: the <c>en</c> value is
/// present and switching <see cref="CultureInfo.CurrentUICulture"/> to
/// <c>zh-Hans</c> returns the Chinese text.
/// </summary>
public sealed class LocalizationTests
{
    [Fact]
    public void Resource_returns_english_and_chinese_values()
    {
        var originalCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("en");

        using var provider = TestServices.Build(services => services.AddWsmLocalization());

        try
        {
            var localizer = provider.GetRequiredService<IStringLocalizer<WindowsSandboxManagerResource>>();

            var english = localizer["EngineUnavailable"];
            Assert.False(english.ResourceNotFound);
            Assert.False(string.IsNullOrWhiteSpace(english.Value));

            CultureInfo.CurrentUICulture = new CultureInfo("zh-Hans");
            var chinese = localizer["EngineUnavailable"];
            Assert.False(chinese.ResourceNotFound);
            Assert.Equal(
                "此主机上没有可用的沙箱引擎。HCS 引擎需要提权进程：请以管理员身份运行（或加入 Hyper-V Administrators 组），或启用 Windows Sandbox 可选功能。",
                chinese.Value);
            Assert.NotEqual(english.Value, chinese.Value);
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }
}
