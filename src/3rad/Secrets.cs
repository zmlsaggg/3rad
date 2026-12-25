namespace ThreeRad;

/// <summary>
/// Build-time OAuth configuration. GitHub Actions replaces these placeholders before publishing.
/// Values embedded in desktop/mobile binaries are public-client identifiers, not confidential secrets.
/// </summary>
internal static class Secrets
{
    internal const string GoogleClientId = "";
    internal const string GoogleClientSecret = "";
}
