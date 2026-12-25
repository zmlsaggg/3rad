using Microsoft.Maui.ApplicationModel;

#if ANDROID
using Android.App;
using AndroidX.Core.App;
using Android.Content;
#endif
#if IOS || MACCATALYST
using UserNotifications;
#endif

namespace ThreeRad.Mobile;

internal static class MobileNotificationService
{
#if ANDROID
    private const string ChannelId = "3rad-browser";
    private const string ChannelName = "Уведомления 3rad";
#endif

    public static async Task<bool> RequestPermissionAsync()
    {
#if ANDROID
        try
        {
            var status = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
            if (status != PermissionStatus.Granted)
                status = await Permissions.RequestAsync<Permissions.PostNotifications>();
            return status == PermissionStatus.Granted;
        }
        catch { return false; }
#elif IOS || MACCATALYST
        try
        {
            var center = UNUserNotificationCenter.Current;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            center.RequestAuthorization(UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound,
                (granted, error) => tcs.TrySetResult(granted && error is null));
            return await tcs.Task;
        }
        catch { return false; }
#else
        return false;
#endif
    }

    public static async Task<bool> ShowAsync(string title, string body)
    {
        var settings = MobileBrowserSettings.Load();
        if (!settings.NotificationsEnabled || !await RequestPermissionAsync())
            return false;

#if ANDROID
        try
        {
            var context = Platform.AppContext;
            var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            if (manager is null)
                return false;

            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var channel = new NotificationChannel(ChannelId, ChannelName, NotificationImportance.Default)
                {
                    Description = "Состояние загрузок и события браузера"
                };
                manager.CreateNotificationChannel(channel);
            }

            var builder = new NotificationCompat.Builder(context, ChannelId);
            if (builder is null)
                return false;
            var icon = context.ApplicationInfo?.Icon ?? Android.Resource.Drawable.IcDialogInfo;
            builder.SetSmallIcon(icon)
                .SetContentTitle(title)
                .SetContentText(body)
                .SetAutoCancel(true)
                .SetShowWhen(true);
            manager.Notify(Random.Shared.Next(1000, 999999), builder.Build());
            return true;
        }
        catch { return false; }
#elif IOS || MACCATALYST
        try
        {
            var content = new UNMutableNotificationContent
            {
                Title = title,
                Body = body,
                Sound = UNNotificationSound.Default
            };
            var trigger = UNTimeIntervalNotificationTrigger.CreateTrigger(1, false);
            var request = UNNotificationRequest.FromIdentifier(
                Guid.NewGuid().ToString("N"), content, trigger);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            UNUserNotificationCenter.Current.AddNotificationRequest(
                request, error => tcs.TrySetResult(error is null));
            return await tcs.Task;
        }
        catch { return false; }
#else
        return false;
#endif
    }
}
