using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Gms.Auth.Api.Identity;
using Android.Gms.Common.Apis;
using Android.Gms.Extensions;
using Android.OS;
using System.Security.Cryptography;

namespace ThreeRad.Mobile;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize |
                           ConfigChanges.Orientation |
                           ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize |
                           ConfigChanges.Density)]
public sealed class MainActivity : MauiAppCompatActivity
{
    private const int DriveAuthorizationRequestCode = 0x3A7;
    private TaskCompletionSource<string>? _authorizationCompletion;

    public static MainActivity? Current { get; private set; }
    public static event Action<bool>? BrowserAppActiveChanged;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Current = this;
    }

    protected override void OnPause()
    {
        BrowserAppActiveChanged?.Invoke(false);
        base.OnPause();
    }

    protected override void OnResume()
    {
        base.OnResume();
        BrowserAppActiveChanged?.Invoke(true);
    }

    public static Task<string> RequestDriveAccessAsync(CancellationToken cancellationToken = default)
    {
        var activity = Current ?? throw new InvalidOperationException("Android activity is not ready.");
        return activity.RequestDriveAccessCoreAsync(cancellationToken);
    }

    private async Task<string> RequestDriveAccessCoreAsync(CancellationToken cancellationToken)
    {
        var request = new AuthorizationRequest.Builder()
            .SetRequestedScopes(new List<Scope>
            {
                new("https://www.googleapis.com/auth/drive.appdata")
            })
            .Build();

        var authorizationClient = Identity.GetAuthorizationClient(this);
        AuthorizationResult result;
        try
        {
            result = await authorizationClient.Authorize(request).AsAsync<AuthorizationResult>();
        }
        catch (Exception ex)
        {
            throw CreateDriveAuthorizationException(ex);
        }
        if (!result.HasResolution)
            return RequireAccessToken(result.AccessToken);

        var completion = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _authorizationCompletion = completion;
        using var registration = cancellationToken.Register(
            () => completion.TrySetCanceled(cancellationToken));

        try
        {
            StartIntentSenderForResult(
                result.PendingIntent!.IntentSender,
                DriveAuthorizationRequestCode,
                null,
                0,
                0,
                0);
        }
        catch (IntentSender.SendIntentException ex)
        {
            completion.TrySetException(ex);
        }

        return await completion.Task.WaitAsync(TimeSpan.FromMinutes(3), cancellationToken);
    }

    public override void OnTrimMemory(TrimMemory level)
    {
        base.OnTrimMemory(level);
        // Forwarded to the tab lifecycle manager, which suspends hidden renderers under pressure.
        if (level >= TrimMemory.RunningCritical)
            MobileMemoryPressure.Raise(MemoryPressureLevel.Critical);
        else if (level >= TrimMemory.RunningLow)
            MobileMemoryPressure.Raise(MemoryPressureLevel.Low);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != DriveAuthorizationRequestCode || _authorizationCompletion is null)
            return;

        if (resultCode != Result.Ok || data is null)
        {
            _authorizationCompletion.TrySetCanceled();
            _authorizationCompletion = null;
            return;
        }

        try
        {
            var result = Identity.GetAuthorizationClient(this).GetAuthorizationResultFromIntent(data);
            _authorizationCompletion.TrySetResult(RequireAccessToken(result.AccessToken));
        }
        catch (Exception ex)
        {
            _authorizationCompletion.TrySetException(CreateDriveAuthorizationException(ex));
        }
        finally
        {
            _authorizationCompletion = null;
        }
    }

    private InvalidOperationException CreateDriveAuthorizationException(Exception inner)
    {
        return new InvalidOperationException(
            "Google не нашёл Android OAuth-клиент для подписи этого APK. Создайте OAuth client типа Android в том же Google Cloud project, указав точные package name и SHA-1 ниже. Не добавляйте client secret в APK.\n\n" +
            $"Package name: {PackageName}\nSHA-1: {GetSigningCertificateSha1()}\n\nИсходная ошибка: {inner.Message}", inner);
    }

    private string GetSigningCertificateSha1()
    {
        try
        {
            var packageInfo = PackageManager!.GetPackageInfo(
                PackageName!, Build.VERSION.SdkInt >= BuildVersionCodes.P
                    ? PackageInfoFlags.SigningCertificates
                    : PackageInfoFlags.Signatures);
            var signer = Build.VERSION.SdkInt >= BuildVersionCodes.P
                ? packageInfo.SigningInfo?.GetApkContentsSigners()?.FirstOrDefault()
                : packageInfo.Signatures?.FirstOrDefault();
            if (signer is null)
                return "не удалось прочитать сертификат подписи";

            var hash = Convert.ToHexString(SHA1.HashData(signer.ToByteArray()));
            return string.Join(":", Enumerable.Range(0, hash.Length / 2)
                .Select(index => hash.Substring(index * 2, 2)));
        }
        catch (Exception ex)
        {
            return "не удалось прочитать SHA-1: " + ex.Message;
        }
    }

    private static string RequireAccessToken(string? token) =>
        !string.IsNullOrWhiteSpace(token)
            ? token
            : throw new InvalidOperationException("Google не выдал access token для Google Drive.");
}
