using Windows.Security.Credentials.UI;
using System.Windows.Interop;
using System.Windows;

namespace HostDesk.App;

internal static class Hello
{
    public static async Task<bool> Verify(Window window)
    {
        if (await UserConsentVerifier.CheckAvailabilityAsync() != UserConsentVerifierAvailability.Available)
            return false;
        var handle = new WindowInteropHelper(window).Handle;
        var status = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(handle,"HostDesk");
        return status == UserConsentVerificationResult.Verified;
    }
}
