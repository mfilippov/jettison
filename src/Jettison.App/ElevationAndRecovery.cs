using System.ComponentModel;
using Jettison.Core;

namespace Jettison.App;

public enum SelectionTransferKind
{
    None,
    Valid,
    Invalid
}

public sealed class SelectionTransferParseResult
{
    public SelectionTransferKind Kind { get; init; }
    public IReadOnlyList<string> ItemIds { get; init; } = [];
    public bool PromptPlan { get; init; }
    public string? ErrorMessage { get; init; }

    public bool IsValid => Kind == SelectionTransferKind.Valid;
    public bool IsInvalid => Kind == SelectionTransferKind.Invalid;

    public static SelectionTransferParseResult None() => new() { Kind = SelectionTransferKind.None };

    public static SelectionTransferParseResult Valid(IReadOnlyList<string> itemIds, bool promptPlan) => new()
    {
        Kind = SelectionTransferKind.Valid,
        ItemIds = itemIds,
        PromptPlan = promptPlan
    };

    public static SelectionTransferParseResult Invalid(string errorMessage) => new()
    {
        Kind = SelectionTransferKind.Invalid,
        ErrorMessage = errorMessage
    };
}

public static class ElevationSelectionTransfer
{
    private const string Select = "--ui-select";
    private const string Empty = "--ui-select-none";
    private const string Prompt = "--ui-prompt-plan";
    private const int MaxLength = 16384;

    public static bool IsUacCancelled(Exception ex) => ex is Win32Exception { NativeErrorCode: 1223 };

    public static SelectionTransferParseResult ParseArgs(IReadOnlyList<string> args, IReadOnlyCollection<string> knownCatalogIds)
    {
        if (!args.Any(a => a.StartsWith(Select, StringComparison.OrdinalIgnoreCase) ||
                           a.StartsWith(Prompt, StringComparison.OrdinalIgnoreCase)))
            return SelectionTransferParseResult.None();

        var invalid = SelectionTransferParseResult.Invalid("Invalid selection. Select the items again.");
        if (args.Count > 7) return invalid;
        string? selection = null;
        bool prompt = false;
        for (int i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--ui-theme" when i + 1 < args.Count && args[i + 1] is "system" or "dark" or "light":
                case "--ui-lang" when i + 1 < args.Count && args[i + 1] is "ru" or "en":
                    i++;
                    break;
                case Prompt when !prompt:
                    prompt = true;
                    break;
                case Empty when selection is null:
                    selection = "";
                    break;
                case Select when selection is null && i + 1 < args.Count && args[i + 1].Length is > 0 and <= MaxLength:
                    selection = args[++i];
                    break;
                default:
                    return invalid;
            }
        }
        if (selection is null || (selection.Length == 0 && prompt)) return invalid;
        if (selection.Length == 0) return SelectionTransferParseResult.Valid([], false);
        var ids = selection.Split(',');
        var known = knownCatalogIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Removing each match also rejects duplicate IDs.
        if (ids.Length > known.Count || ids.Any(id => !known.Remove(id))) return invalid;
        return SelectionTransferParseResult.Valid(ids, prompt);
    }

    public static List<string> BuildRelaunchArgs(IReadOnlyList<string>? selectedIds, IReadOnlyCollection<string> knownCatalogIds,
        bool promptPlan, string? themeMode = null, string? language = null)
    {
        var args = new List<string>();
        if (themeMode is "system" or "dark" or "light") args.AddRange(["--ui-theme", themeMode]);
        if (language is "ru" or "en") args.AddRange(["--ui-lang", language]);
        if (selectedIds is { Count: > 0 })
        {
            if (selectedIds.Any(id => !knownCatalogIds.Contains(id, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Unknown selection.");
            args.AddRange([Select, string.Join(",", selectedIds)]);
        }
        else args.Add(Empty);
        if (promptPlan) args.Add(Prompt);
        if (!ParseArgs(args, knownCatalogIds).IsValid)
            throw new InvalidOperationException("Cannot transfer this selection.");
        return args;
    }
}

public enum ProvisioningVerificationStatus
{
    NotApplicable,
    VerifiedPresent,
    StillMissing,
    Unverified
}

public sealed record ReinstallVerificationResult(string TargetName, int ExitCode, string Output)
{
    public bool IsConfirmedCurrentUserRecovery { get; init; }
    public string? VerificationError { get; init; }
    public ProvisioningVerificationStatus ProvisioningStatus { get; init; }
}

public static class ReinstallVerifier
{
    public static ReinstallVerificationResult VerifyAppx(string targetName, string? packageName,
        bool provisionedRemoved, int exitCode, string output, Func<string, AppxBatchQueryResult> queryAppx)
    {
        var result = new ReinstallVerificationResult(targetName, exitCode, output)
        { ProvisioningStatus = ProvisioningVerificationStatus.Unverified };
        if (exitCode != 0) return result;
        try
        {
            if (string.IsNullOrWhiteSpace(packageName)) return result with { VerificationError = "Missing package ID." };
            var query = queryAppx(packageName);
            if (query.CurrentUserUnavailable || !query.Items.TryGetValue(packageName, out var state))
                return result with { VerificationError = query.CurrentUserQuery.Error ?? "Package inventory unavailable." };
            return result with
            {
                IsConfirmedCurrentUserRecovery = state.CurrentUserInstalled,
                ProvisioningStatus = state.ProvisioningUnknown || query.ProvisionedUnavailable
                    ? ProvisioningVerificationStatus.Unverified
                    : state.ProvisionedInstalled ? ProvisioningVerificationStatus.VerifiedPresent
                    : provisionedRemoved ? ProvisioningVerificationStatus.StillMissing : ProvisioningVerificationStatus.NotApplicable
            };
        }
        catch (Exception ex) { return result with { VerificationError = ex.Message }; }
    }

    public static ReinstallVerificationResult VerifyOneDrive(string targetName, int exitCode, string output,
        Func<OneDriveState> scanOneDrive)
    {
        var result = new ReinstallVerificationResult(targetName, exitCode, output);
        if (exitCode != 0) return result;
        try
        {
            var live = scanOneDrive();
            if (live.SetupRunning || (live.Installed && !live.OneDriveExeExists))
                return result with { VerificationError = "OneDrive installation is incomplete." };
            return result with { IsConfirmedCurrentUserRecovery = live.OneDriveExeExists };
        }
        catch (Exception ex) { return result with { VerificationError = ex.Message }; }
    }

    public static string FormatStatusMessage(ReinstallVerificationResult result, bool isRussian)
    {
        var name = result.TargetName;
        if (result.ExitCode != 0)
            return isRussian ? $"Код ошибки WinGet для {name} — {result.ExitCode}." : $"WinGet failed for {name} with code {result.ExitCode}.";
        if (result.VerificationError is { } error)
            return isRussian ? $"Не удалось проверить установку {name}. {error}" : $"Could not verify installation of {name}. {error}";
        if (!result.IsConfirmedCurrentUserRecovery)
            return isRussian ? $"{name} по-прежнему отсутствует у текущего пользователя." : $"{name} is still absent for the current user.";
        var message = isRussian ? $"{name} установлен для текущего пользователя." : $"{name} is installed for the current user.";
        return message + (result.ProvisioningStatus switch
        {
            ProvisioningVerificationStatus.Unverified => isRussian
                ? " Установка для новых пользователей не проверена." : " Provisioning for new users is unverified.",
            ProvisioningVerificationStatus.StillMissing => isRussian
                ? " Для новых пользователей пакет не восстановлен." : " Provisioning for new users is still missing.",
            _ => ""
        });
    }

    public static string FormatDialogMessage(ReinstallVerificationResult result, bool isRussian) =>
        FormatStatusMessage(result, isRussian) + (result.IsConfirmedCurrentUserRecovery ? "" : "\n\n" + result.Output);
}
