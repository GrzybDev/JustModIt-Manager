using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;

namespace JustModIt.Manager.Core.Settings;

/// <summary>
/// The format of <c>settings.json</c>, which loads the prototype's files (version 0) with the few names that changed
/// since, and falls back to a value's own default when it cannot be read, so one bad value never resets the others.
/// </summary>
public sealed class SettingsFormat : IJsonDocumentFormat<AppSettings>
{
    private const string StartWithSystem = "startWithSystem";
    private const string CloseBehaviorName = "closeBehavior";
    private const string AutoInstallProjects = "autoInstallProjects";
    private const string AutoUpdateProjects = "autoUpdateProjects";
    private const string ReapplyAfterGameUpdate = "reapplyAfterGameUpdate";
    private const string AutoUpdateApp = "autoUpdateApp";
    private const string UpdatePrereleases = "updatePrereleases";
    private const string SendErrorReports = "sendErrorReports";
    private const string ShowNotifications = "showNotifications";
    private const string BlurAdultContent = "blurAdultContent";
    private const string AchievementTexts = "achievementTexts";
    private const string AcceptedVersionName = "acceptedVersion";
    private const string AcceptedRelease = "release";
    private const string AcceptedBuild = "build";
    private const string AutoAchievementTexts = "autoAchievementTexts";
    private const string AchievementClassicMode = "achievementClassicMode";
    private const string CreatorMode = "creatorMode";
    private const string OnboardingCompleted = "onboardingCompleted";
    private const string OnboardingStep = "onboardingStep";
    private const string BackgroundNoticeShown = "backgroundNoticeShown";
    private const string ControlsHintShown = "controlsHintShown";
    private const string SystemTitleBar = "systemTitleBar";
    private const string BackupLocationName = "backupLocation";
    private const string CustomBackupFolder = "customBackupFolder";
    private const string PreferredTeams = "preferredTeams";
    private const string Games = "games";
    private const string LibraryFolders = "libraryFolders";
    private const string AdultContentConfirmedUntil = "adultContentConfirmedUntil";
    private const string RevealedAdultGames = "revealedAdultGames";
    private const string RecentCreatorProjects = "recentCreatorProjects";
    private const string InstallationId = "installationId";

    // Version 0 stored the inverse of BlurAdultContent and named the automation after the only kind of project it knew.
    private const string LegacyShowAdultContent = "showAdultContent";
    private const string LegacyAutoInstallProjects = "autoInstallTranslations";
    private const string LegacyAutoUpdateProjects = "autoUpdateTranslations";

    // Keeping the app running once its window closed, and its notice, were named after the tray, which some desktops lack.
    private const string LegacyMinimizeToTray = "MinimizeToTray";
    private const string LegacyTrayNoticeShown = "trayNoticeShown";

    private const string AutoInstall = "autoInstall";
    private const string AutoUpdate = "autoUpdate";
    private const string ProjectId = "projectId";
    private const string VariantName = "variantName";
    private const string FeaturesName = "features";
    private const string IsHidden = "isHidden";
    private const string Store = "store";
    private const string FolderPath = "path";

    public static SettingsFormat Instance { get; } = new();

    public int CurrentVersion => 1;

    public IReadOnlySet<string> KnownProperties { get; } = FrozenSet.Create(StringComparer.Ordinal,
        StartWithSystem, CloseBehaviorName, AutoInstallProjects, AutoUpdateProjects, ReapplyAfterGameUpdate,
        AutoUpdateApp, UpdatePrereleases, SendErrorReports, ShowNotifications, BlurAdultContent, AchievementTexts,
        AutoAchievementTexts, AchievementClassicMode, CreatorMode, OnboardingCompleted, OnboardingStep,
        BackgroundNoticeShown, ControlsHintShown, SystemTitleBar, BackupLocationName, CustomBackupFolder, PreferredTeams, Games,
        LibraryFolders, AdultContentConfirmedUntil, RevealedAdultGames, RecentCreatorProjects, InstallationId, LegacyShowAdultContent,
        LegacyAutoInstallProjects, LegacyAutoUpdateProjects, LegacyTrayNoticeShown);

    public AppSettings Read(JsonElement root, int version)
    {
        var defaults = AppSettings.Default;
        bool? Legacy(string name) => version == 0 ? root.GetBooleanOrNull(name) : null;
        var blurAdultContent = root.GetBooleanOrNull(BlurAdultContent)
            ?? !Legacy(LegacyShowAdultContent)
            ?? defaults.BlurAdultContent;
        var customBackupFolder = root.GetFullPathOrNull(CustomBackupFolder);
        var backupLocation = root.GetEnumOrNull<BackupLocation>(BackupLocationName) is { } location
            && (location != BackupLocation.CustomFolder || customBackupFolder is not null)
                ? location
                : defaults.BackupLocation;
        return new AppSettings
        {
            StartWithSystem = root.GetBooleanOrNull(StartWithSystem) ?? defaults.StartWithSystem,
            CloseBehavior = root.GetTextOrNull(CloseBehaviorName) == LegacyMinimizeToTray
                ? CloseBehavior.KeepRunning
                : root.GetEnumOrNull<CloseBehavior>(CloseBehaviorName) ?? defaults.CloseBehavior,
            AutoInstallProjects = root.GetBooleanOrNull(AutoInstallProjects) ?? Legacy(LegacyAutoInstallProjects)
                ?? defaults.AutoInstallProjects,
            AutoUpdateProjects = root.GetBooleanOrNull(AutoUpdateProjects) ?? Legacy(LegacyAutoUpdateProjects)
                ?? defaults.AutoUpdateProjects,
            ReapplyAfterGameUpdate = root.GetBooleanOrNull(ReapplyAfterGameUpdate) ?? defaults.ReapplyAfterGameUpdate,
            AutoUpdateApp = root.GetBooleanOrNull(AutoUpdateApp) ?? defaults.AutoUpdateApp,
            UpdatePrereleases = root.GetBooleanOrNull(UpdatePrereleases) ?? defaults.UpdatePrereleases,
            SendErrorReports = root.GetBooleanOrNull(SendErrorReports) ?? defaults.SendErrorReports,
            ShowNotifications = root.GetBooleanOrNull(ShowNotifications) ?? defaults.ShowNotifications,
            BlurAdultContent = blurAdultContent,
            AchievementTexts = root.GetBooleanOrNull(AchievementTexts) ?? defaults.AchievementTexts,
            AutoAchievementTexts = root.GetBooleanOrNull(AutoAchievementTexts) ?? defaults.AutoAchievementTexts,
            AchievementClassicMode = root.GetBooleanOrNull(AchievementClassicMode) ?? defaults.AchievementClassicMode,
            CreatorMode = root.GetBooleanOrNull(CreatorMode) ?? defaults.CreatorMode,
            OnboardingCompleted = root.GetBooleanOrNull(OnboardingCompleted) ?? defaults.OnboardingCompleted,
            OnboardingStep = root.GetInt32OrNull(OnboardingStep) is >= 0 and var step ? step : defaults.OnboardingStep,
            BackgroundNoticeShown = root.GetBooleanOrNull(BackgroundNoticeShown) ?? root.GetBooleanOrNull(LegacyTrayNoticeShown)
                ?? defaults.BackgroundNoticeShown,
            ControlsHintShown = root.GetBooleanOrNull(ControlsHintShown) ?? defaults.ControlsHintShown,
            SystemTitleBar = root.GetBooleanOrNull(SystemTitleBar) ?? defaults.SystemTitleBar,
            BackupLocation = backupLocation,
            CustomBackupFolder = customBackupFolder,
            PreferredTeams = ReadIds(root, PreferredTeams),
            Games = ReadGames(root.GetOrNull(Games, JsonValueKind.Object)),
            LibraryFolders = ReadLibraryFolders(root),
            AdultContentConfirmedUntil = root.GetDateTimeOffsetOrNull(AdultContentConfirmedUntil),
            RevealedAdultGames = ReadIds(root, RevealedAdultGames),
            RecentCreatorProjects = [.. root.GetStrings(RecentCreatorProjects).Where(Path.IsPathFullyQualified).Distinct(PathComparison.Comparer)],
            InstallationId = root.GetGuidOrNull(InstallationId),
        };
    }

    public void Write(Utf8JsonWriter writer, AppSettings document)
    {
        writer.WriteBoolean(StartWithSystem, document.StartWithSystem);
        writer.WriteString(CloseBehaviorName, document.CloseBehavior.ToString());
        writer.WriteBoolean(AutoInstallProjects, document.AutoInstallProjects);
        writer.WriteBoolean(AutoUpdateProjects, document.AutoUpdateProjects);
        writer.WriteBoolean(ReapplyAfterGameUpdate, document.ReapplyAfterGameUpdate);
        writer.WriteBoolean(AutoUpdateApp, document.AutoUpdateApp);
        writer.WriteBoolean(UpdatePrereleases, document.UpdatePrereleases);
        writer.WriteBoolean(SendErrorReports, document.SendErrorReports);
        writer.WriteBoolean(ShowNotifications, document.ShowNotifications);
        writer.WriteBoolean(BlurAdultContent, document.BlurAdultContent);
        writer.WriteBoolean(AchievementTexts, document.AchievementTexts);
        writer.WriteBoolean(AutoAchievementTexts, document.AutoAchievementTexts);
        writer.WriteBoolean(AchievementClassicMode, document.AchievementClassicMode);
        writer.WriteBoolean(CreatorMode, document.CreatorMode);
        writer.WriteBoolean(OnboardingCompleted, document.OnboardingCompleted);
        writer.WriteNumber(OnboardingStep, document.OnboardingStep);
        writer.WriteBoolean(BackgroundNoticeShown, document.BackgroundNoticeShown);
        writer.WriteBoolean(ControlsHintShown, document.ControlsHintShown);
        writer.WriteBoolean(SystemTitleBar, document.SystemTitleBar);
        writer.WriteString(BackupLocationName, document.BackupLocation.ToString());
        writer.WriteIfSet(CustomBackupFolder, document.CustomBackupFolder);
        writer.WriteStrings(PreferredTeams, document.PreferredTeams.Select(id => id.ToString()));

        writer.WriteStartObject(Games);
        // Sorted, so a file changes only where a game changed.
        foreach (var (key, preferences) in document.Games.OrderBy(game => game.Key.ToString(), StringComparer.Ordinal))
        {
            writer.WriteStartObject(key.ToString());
            writer.WriteIfSet(AutoInstall, preferences.AutoInstall);
            writer.WriteIfSet(AutoUpdate, preferences.AutoUpdate);
            writer.WriteIfSet(ProjectId, preferences.ProjectId?.ToString());
            WriteFeatures(writer, preferences.Features);
            if (preferences.IsHidden)
            {
                writer.WriteBoolean(IsHidden, true);
            }

            writer.WriteIfSet(AchievementTexts, preferences.AchievementTexts);
            if (preferences.AcceptedVersion is { } accepted)
            {
                writer.WriteStartObject(AcceptedVersionName);
                writer.WriteString(AcceptedRelease, accepted.Release.ToString("D"));
                writer.WriteIfSet(AcceptedBuild, accepted.Build);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();

        writer.WriteStartArray(LibraryFolders);
        foreach (var folder in document.LibraryFolders)
        {
            writer.WriteStartObject();
            writer.WriteString(Store, folder.Store.Value);
            writer.WriteString(FolderPath, folder.Path);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteIfSet(AdultContentConfirmedUntil, document.AdultContentConfirmedUntil);
        writer.WriteStrings(RevealedAdultGames, document.RevealedAdultGames.Select(id => id.ToString()));
        writer.WriteStrings(RecentCreatorProjects, document.RecentCreatorProjects);
        writer.WriteIfSet(InstallationId, document.InstallationId?.ToString());
    }

    private static void WriteFeatures(Utf8JsonWriter writer, ValueDictionary<Guid, ValueDictionary<string, bool>> features)
    {
        if (features.Count == 0)
        {
            return;
        }

        writer.WriteStartObject(FeaturesName);
        foreach (var (project, chosen) in features.OrderBy(entry => entry.Key))
        {
            writer.WriteStartObject(project.ToString("D"));
            foreach (var (key, on) in chosen.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                writer.WriteBoolean(key, on);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static ValueDictionary<GameKey, GamePreferences> ReadGames(JsonElement? games)
    {
        if (games is not { } entries)
        {
            return default;
        }

        var result = ImmutableDictionary.CreateBuilder<GameKey, GamePreferences>();
        foreach (var game in entries.EnumerateObject())
        {
            if (!GameKey.TryParse(game.Name, out var key) || game.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var preferences = new GamePreferences
            {
                AutoInstall = game.Value.GetBooleanOrNull(AutoInstall),
                AutoUpdate = game.Value.GetBooleanOrNull(AutoUpdate),
                ProjectId = game.Value.GetGuidOrNull(ProjectId),
                VariantName = game.Value.GetTextOrNull(VariantName),
                Features = ReadFeatures(game.Value.GetOrNull(FeaturesName, JsonValueKind.Object)),
                IsHidden = game.Value.GetBooleanOrNull(IsHidden) ?? false,
                AchievementTexts = game.Value.GetBooleanOrNull(AchievementTexts),
                AcceptedVersion = game.Value.GetOrNull(AcceptedVersionName, JsonValueKind.Object) is { } accepted
                    && accepted.GetGuidOrNull(AcceptedRelease) is { } release
                    ? new AcceptedVersion(release, accepted.GetTextOrNull(AcceptedBuild))
                    : null,
            };
            if (preferences != GamePreferences.Default)
            {
                result[key] = preferences;
            }
        }

        return new ValueDictionary<GameKey, GamePreferences>(result.ToImmutable());
    }

    private static ValueDictionary<Guid, ValueDictionary<string, bool>> ReadFeatures(JsonElement? features)
    {
        if (features is not { } projects)
        {
            return default;
        }

        var result = ImmutableDictionary.CreateBuilder<Guid, ValueDictionary<string, bool>>();
        foreach (var project in projects.EnumerateObject())
        {
            if (!Guid.TryParse(project.Name, out var id) || project.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var chosen = ImmutableDictionary.CreateBuilder<string, bool>(StringComparer.Ordinal);
            foreach (var feature in project.Value.EnumerateObject())
            {
                if (feature.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    chosen[feature.Name] = feature.Value.GetBoolean();
                }
            }

            if (chosen.Count > 0)
            {
                result[id] = new ValueDictionary<string, bool>(chosen.ToImmutable());
            }
        }

        return new ValueDictionary<Guid, ValueDictionary<string, bool>>(result.ToImmutable());
    }

    private static ValueList<Guid> ReadIds(JsonElement root, string name) =>
    [
        .. root.GetStrings(name).Select(id => Guid.TryParse(id, out var uuid) ? uuid : Guid.Empty)
            .Where(uuid => uuid != Guid.Empty).Distinct(),
    ];

    private static ValueList<LibraryFolder> ReadLibraryFolders(JsonElement root)
    {
        var settings = AppSettings.Default;
        foreach (var entry in root.GetItems(LibraryFolders))
        {
            if (StoreId.TryParse(entry.GetTextOrNull(Store), out var store) && entry.GetFullPathOrNull(FolderPath) is { } path)
            {
                settings = settings.WithLibraryFolder(new LibraryFolder(store, path));
            }
        }

        return settings.LibraryFolders;
    }
}
