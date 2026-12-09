using NitroLite.Core;

namespace NitroLite.Windows;

/// <summary>
/// The GitHub release check and the self-replacing install, through <see cref="UpdateService"/>.
/// </summary>
/// <remarks>
/// The service is static and already knows the repository, the digest rule and the issue template, so this adapter only
/// translates its <c>UpdateInfo</c> into the shared shape. A development build reports
/// <see cref="IsPackaged"/> false, which is what makes the card offer the release page instead of a download that could
/// not replace the running executable.
/// </remarks>
public sealed class WindowsUpdateService : IUpdateService
{
    public string CurrentVersionText => UpdateService.CurrentVersionText;

    public bool IsPackaged => UpdateService.IsPackaged;

    public string ReleasePageUrl => UpdateService.ReleasePageUrl;

    /// <summary>
    /// The check that tells "no newer release" apart from "the check failed". The interface default maps a null from
    /// <see cref="CheckAsync"/> to "up to date", which told an offline machine it had the latest version.
    /// </summary>
    public Task<UpdateCheckOutcome> CheckForUpdateAsync(CancellationToken cancellationToken = default) =>
        UpdateService.CheckForUpdateAsync(UpdateService.WindowsAssetSuffix, cancellationToken);

    public async Task<UpdateCheckResult?> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var info = await UpdateService.CheckAsync(cancellationToken).ConfigureAwait(false);
            if (info == null) return null;

            return new UpdateCheckResult(
                info.DisplayVersion,
                UpdateService.ReleaseNotesUrl(info),
                info.Sha256,
                info.DownloadUrl,
                info.AssetName,
                info.SizeBytes);
        }
        catch (Exception ex)
        {
            // A machine with no network is not an error to report; the card says "could not check" only when the user
            // asked, and that decision belongs to the caller.
            AppLog.Warn("Update could not be checked", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Downloads, verifies and swaps the executable. Every refusal is a returned reason rather than an exception: the
    /// card has to be able to print why the update did not happen.
    /// </summary>
    /// <remarks>
    /// The digest is not optional. NitroLite is unsigned, so the SHA-256 GitHub publishes for the asset is the only
    /// thing standing between the user and a tampered build; a release without one is not installed automatically.
    /// </remarks>
    public Task<UpdateInstallResult> InstallAsync(
        UpdateCheckResult result, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        => InstallCoreAsync(
            result, AppContext.BaseDirectory, IsPackaged, UpdateService.IsTrustedDownloadUrl,
            (url, sizeBytes, onProgress, token) => UpdateService.DownloadAsync(url, sizeBytes, onProgress, token),
            progress, cancellationToken);

    /// <summary>
    /// The install without the facts of this process — where the app runs from, whether this build is packaged, which
    /// addresses are trusted and how a package is fetched. <see cref="InstallAsync"/> supplies the real ones; a test
    /// supplies a folder of its own and a download that needs no network.
    /// </summary>
    /// <param name="result">The release to install.</param>
    /// <param name="installDirectory">The folder the package's files are copied into.</param>
    /// <param name="isPackaged">Whether the running build can replace itself.</param>
    /// <param name="isTrusted">Decides whether the release's download address may be used.</param>
    /// <param name="download">Fetches the package and returns its path; the caller deletes it afterwards.</param>
    /// <param name="cancellationToken">The user's cancellation. A download it ends is reported as
    /// <see cref="UpdateInstallResult.CancelledByUser()"/>, not as a failure.</param>
    internal static async Task<UpdateInstallResult> InstallCoreAsync(
        UpdateCheckResult result,
        string installDirectory,
        bool isPackaged,
        Func<string?, bool> isTrusted,
        Func<string, long, IProgress<double>?, CancellationToken, Task<string>> download,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (!isPackaged) return UpdateInstallResult.Fail(Loc.T("Bu derleme kendini güncelleyemez."));

        if (result.DownloadUrl is not { Length: > 0 } url || !isTrusted(url))
            return UpdateInstallResult.Fail(Loc.T("Sürüm paketi için güvenli bir indirme adresi yok."));

        if (string.IsNullOrWhiteSpace(result.Sha256))
            return UpdateInstallResult.Fail(
                Loc.T("Sürüm paketi için yayınlanmış bir özet yok; doğrulanamayan bir dosya kurulmaz."));

        string? package = null;
        string? staging = null;
        try
        {
            package = await download(url, result.SizeBytes, progress, cancellationToken).ConfigureAwait(false);

            // One open handle for the digest check and the extraction, so the file that was verified is the file that
            // is unpacked; every staged file is checked again as it is copied into the install folder.
            if (!UpdateService.TryExtractVerifiedToStaging(package, result.Sha256, out var staged) || staged == null)
                return UpdateInstallResult.Fail(Loc.T("İndirilen paket yayınlanan özetle eşleşmiyor; kurulmadı."));

            staging = staged.Directory;
            var executable = UpdateService.InstallFromStaging(staged, installDirectory);

            AppLog.Info("Update installed", $"{result.DisplayVersion} → {executable}");
            return UpdateInstallResult.Installed(executable);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The user cancelled from the card. It is the one "failure" that is not one, so it is not logged as a
            // warning and the card does not print it as an error.
            return UpdateInstallResult.CancelledByUser();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Update could not be installed", ex.ToString());
            return UpdateInstallResult.Fail(Loc.T($"Güncelleme kurulamadı: {ex.Message}"));
        }
        finally
        {
            // The package and the staging folder are both under %TEMP% and both are useless once the swap is done or
            // has failed. Leaving them behind is how a failed update used to fill the drive.
            UpdateService.CleanUp(package, staging);
        }
    }

    public string ReleaseNotesUrl(UpdateCheckResult? result) =>
        result?.ReleaseNotesUrl is { Length: > 0 } url && UpdateService.IsSafeHttpsUrl(url)
            ? url
            : UpdateService.ReleasePageUrl;

    public string BuildIssueBody(string version, string osDescription, string machineModel, string language) =>
        UpdateService.BuildIssueBody(version, osDescription, machineModel, language);

    public string GetMachineModel() => UpdateService.GetMachineModel();

    public string BuildIssueUrl(string title, string body) => UpdateService.BuildIssueUrl(title, body);
}
