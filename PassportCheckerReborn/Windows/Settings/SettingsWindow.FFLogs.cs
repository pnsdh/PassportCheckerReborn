using System;
using System.Numerics;
using System.Threading.Tasks;

namespace PassportCheckerReborn.Windows;

public partial class SettingsWindow
{
    private const string FFLogsClientsUrl = "https://www.fflogs.com/api/clients/";
    private const string FFLogsExampleClientName = "PassportCheckerReborn";
    private const string FFLogsExampleRedirectUrl = "https://example.com/";

    private string fflogsClientIdInput = Plugin.Configuration.FFLogsClientId;
    private string fflogsClientSecretInput = Plugin.Configuration.FFLogsClientSecret;
    private string fflogsTestMessage = string.Empty;
    private bool fflogsTestSucceeded;
    private bool fflogsTestInProgress;
    private bool fflogsGuideExpanded;

    // FFLogs API usage display (this build's own card).
    private string fflogsUsageText = string.Empty;
    private bool fflogsUsageInProgress;
    private bool fflogsUsageRequested;

    private void DrawFFLogsPage()
    {
        var cfg = Configuration;
        var s = M3.Scheme;

        if (cfg.EnableFFLogsIntegrationOverlay && !cfg.HasFFLogsCredentials())
        {
            M3Widgets.Banner("##fflogs_missing", "FFLogs is turned on, but no API client is saved yet. Add one below.",
                M3Severity.Warning, FontAwesomeIcon.ExclamationTriangle);
            ImGui.Dummy(new Vector2(0f, M3.Space2));
        }

        using (M3Card.Begin("fflogs_integration", "Integration", FontAwesomeIcon.ChartBar))
        {
            var enabled = cfg.EnableFFLogsIntegrationOverlay;
            if (M3Widgets.RowSwitch("Show FFLogs data in overlays", ref enabled,
                    "Adds an FFLogs column with clears and parses to the member info and party list overlays."))
            {
                cfg.EnableFFLogsIntegrationOverlay = enabled;
                cfg.Save();
            }

            var autoFetch = cfg.AutoFetchFFLogsWhenResolved;
            if (M3Widgets.RowSwitch("Automatically look up FFLogs data once all names are resolved", ref autoFetch,
                    "Runs a lookup automatically when every name resolves. Spends FFLogs API points (see below)."))
            {
                cfg.AutoFetchFFLogsWhenResolved = autoFetch;
                cfg.Save();
            }
        }

        using (M3Card.Begin("fflogs_client", "API client", FontAwesomeIcon.Key,
                   subtitle: "Create a client on FFLogs, then paste its ID and secret here."))
        {
            _ = M3Widgets.RowText("Client ID###fflogs_client_id", ref fflogsClientIdInput, Loc.T("Paste your client ID"), maxLength: 128);
            _ = M3Widgets.RowText("Client secret###fflogs_client_secret", ref fflogsClientSecretInput, Loc.T("Paste your client secret"),
                maxLength: 128, password: true);

            var testing = fflogsTestInProgress;
            BeginActionRow();
            if (M3Widgets.Button("##fflogs_save", testing ? "Testing…" : "Save & test", M3ButtonStyle.Filled,
                    testing ? FontAwesomeIcon.HourglassHalf : FontAwesomeIcon.Plug, enabled: !testing))
            {
                SaveAndTestFFLogsCredentials();
            }

            var dirty = fflogsClientIdInput != cfg.FFLogsClientId || fflogsClientSecretInput != cfg.FFLogsClientSecret;
            if (testing)
            {
                StatusLine(FontAwesomeIcon.HourglassHalf, Loc.T("Checking your credentials with FFLogs…"), Muted);
            }
            else if (dirty)
            {
                StatusLine(FontAwesomeIcon.PencilAlt, Loc.T("Unsaved changes."), s.Warning);
            }
            else if (!string.IsNullOrEmpty(fflogsTestMessage))
            {
                StatusLine(fflogsTestSucceeded ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.TimesCircle,
                    fflogsTestMessage, fflogsTestSucceeded ? s.Success : s.Error);
            }
        }

        if (cfg.HasFFLogsCredentials())
        {
            DrawFFLogsUsageCard();
        }

        using (var guide = M3ExpandableCard.Begin("fflogs_guide", "How to get API credentials", ref fflogsGuideExpanded,
                   FontAwesomeIcon.QuestionCircle))
        {
            if (guide.Expanded)
            {
                // Steps are numbered here, so their text is translated before the library sees it.
                if (StepRow(1, Loc.T("Open the FFLogs API clients page."), "fflogs_step_open", "Open", FontAwesomeIcon.ExternalLinkAlt))
                {
                    OpenUrl(FFLogsClientsUrl);
                }

                StepRow(2, Loc.T("Click \"Create Client\" in the top-right corner."));
                CopyStepRow(3, string.Format(Loc.T("Enter a client name, such as {0}."), FFLogsExampleClientName), "fflogs_step_name", FFLogsExampleClientName);
                CopyStepRow(4, string.Format(Loc.T("Enter any redirect URL, such as {0}"), FFLogsExampleRedirectUrl), "fflogs_step_redirect", FFLogsExampleRedirectUrl);
                StepRow(5, Loc.T("Leave \"Public Client\" unchecked."));
                StepRow(6, Loc.T("Copy the generated client ID and secret into the fields above."));
                StepRow(7, Loc.T("Click Save & test to check them."));
                StatusLine(FontAwesomeIcon.ShieldAlt, Loc.T("The client secret is only shown once. Keep it private."), s.Warning);
            }
        }
    }

    /// <summary>FFLogs API points spent this hour, shown once credentials are saved.</summary>
    private void DrawFFLogsUsageCard()
    {
        using var card = M3Card.Begin("fflogs_usage", "API Usage", FontAwesomeIcon.TachometerAlt);

        // Prefer the counters piggybacked onto recent FFLogs traffic; only spend a dedicated request to
        // seed the display when no query has carried them yet.
        var usage = plugin.FFLogsService.GetCachedRateLimit();
        var text = usage is { } u
            ? FormatFFLogsUsage(u.PointsSpentThisHour, u.LimitPerHour, u.PointsResetInSeconds)
            : fflogsUsageInProgress ? "Checking…" : fflogsUsageText;

        if (usage is null && !fflogsUsageRequested && !fflogsUsageInProgress)
        {
            fflogsUsageRequested = true;
            fflogsUsageInProgress = true;
            _ = RefreshFFLogsUsageAsync();
        }

        if (M3Widgets.RowButton("Points this hour###fflogs_usage_refresh", "Refresh", text, icon: FontAwesomeIcon.Sync))
        {
            fflogsUsageInProgress = true;
            _ = RefreshFFLogsUsageAsync();
        }
    }

    private void SaveAndTestFFLogsCredentials()
    {
        fflogsClientIdInput = fflogsClientIdInput.Trim();
        fflogsClientSecretInput = fflogsClientSecretInput.Trim();
        Configuration.FFLogsClientId = fflogsClientIdInput;
        Configuration.FFLogsClientSecret = fflogsClientSecretInput;
        Configuration.Save();
        fflogsTestMessage = string.Empty;
        fflogsTestInProgress = true;
        fflogsUsageRequested = false;  // re-fetch usage with the new credentials

        _ = TestFFLogsCredentialsAsync();
    }

    private async Task TestFFLogsCredentialsAsync()
    {
        try
        {
            var accepted = await plugin.FFLogsService.TestCredentialsAsync(
                Configuration.FFLogsClientId,
                Configuration.FFLogsClientSecret);

            fflogsTestSucceeded = accepted;
            fflogsTestMessage = accepted ? Loc.T("FFLogs accepted these credentials.") : Loc.T("FFLogs rejected these credentials.");
        }
        catch (Exception ex)
        {
            fflogsTestSucceeded = false;
            fflogsTestMessage = string.Format(Loc.T("The test failed: {0}"), ex.Message);
            Plugin.Log.Warning(ex, "[SettingsWindow] FFLogs credential test failed.");
        }
        finally
        {
            fflogsTestInProgress = false;
        }
    }

    private static string FormatFFLogsUsage(double spent, int limit, int resetSeconds)
        => string.Format(Loc.T("{0} / {1} points used this hour (resets in {2} min)"),
            spent.ToString("F0"), limit, Math.Max(0, resetSeconds / 60));

    private async Task RefreshFFLogsUsageAsync()
    {
        try
        {
            var rl = await plugin.FFLogsService.GetRateLimitAsync();
            fflogsUsageText = rl is { } r
                ? FormatFFLogsUsage(r.PointsSpentThisHour, r.LimitPerHour, r.PointsResetInSeconds)
                : "Could not retrieve API usage.";
        }
        catch (Exception ex)
        {
            fflogsUsageText = "Could not retrieve API usage.";
            Plugin.Log.Warning(ex, "[PassportCheckerReborn] FFLogs usage check failed.");
        }
        finally
        {
            fflogsUsageInProgress = false;
        }
    }
}
