using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Gms.Auth.Api.Identity;
using Android.Gms.Common.Api;
using Android.Gms.Extensions;
using Android.OS;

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
    private IAuthorizationClient? _authorizationClient;

    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Current = this;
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

        _authorizationClient = Identity.GetAuthorizationClient(this);
        var result = await _authorizationClient.Authorize(request).AsAsync<AuthorizationResult>();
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

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != DriveAuthorizationRequestCode || _authorizationCompletion is null)
            return;

        if (resultCode != Result.Ok || data is null || _authorizationClient is null)
        {
            _authorizationCompletion.TrySetCanceled();
            _authorizationCompletion = null;
            return;
        }

        try
        {
            var result = _authorizationClient.GetAuthorizationResultFromIntent(data);
            _authorizationCompletion.TrySetResult(RequireAccessToken(result.AccessToken));
        }
        catch (Exception ex)
        {
            _authorizationCompletion.TrySetException(ex);
        }
        finally
        {
            _authorizationCompletion = null;
        }
    }

    private static string RequireAccessToken(string? token) =>
        !string.IsNullOrWhiteSpace(token)
            ? token
            : throw new InvalidOperationException("Google не выдал access token для Google Drive.");
}
