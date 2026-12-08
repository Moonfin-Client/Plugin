using Emby.Plugins.Moonfin.Api;
using Emby.Plugins.Moonfin.Models;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// Two fields hold the details blur. Smart-TV still pushes a stale detailsBackdropBlur, so the
/// detailsScreenBlur every other app syncs has to win.
/// </summary>
public class DetailsBlurTests
{
    [Fact]
    public void DetailsScreenBlurWinsWhenBothAreSet()
    {
        Assert.Equal(5, SettingsService.ResolveBackdropBlur(new MoonfinSettingsProfile { DetailsScreenBlur = "5", DetailsBackdropBlur = 30 }));
    }

    [Fact]
    public void AnOldClientsDetailsBackdropBlurIsStillRead()
    {
        Assert.Equal(15, SettingsService.ResolveBackdropBlur(new MoonfinSettingsProfile { DetailsBackdropBlur = 15 }));
        Assert.Equal(15, SettingsService.ResolveBackdropBlur(new MoonfinSettingsProfile { DetailsScreenBlur = "lots", DetailsBackdropBlur = 15 }));
        Assert.Equal(0, SettingsService.ResolveBackdropBlur(new MoonfinSettingsProfile()));
    }
}
