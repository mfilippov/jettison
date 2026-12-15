namespace Jettison.Core;

internal readonly record struct AppxRemoval(bool CurrentUser, bool Provisioned)
{
    internal static AppxRemoval Needed(CatalogItem item, AppxItemState? live) =>
        new(item.RemoveCurrentUser && live?.CurrentUserInstalled == true,
            item.RemoveProvisioned && live?.ProvisionedInstalled == true);

    internal bool Covers(AppxRemoval needed) =>
        (!needed.CurrentUser || CurrentUser) && (!needed.Provisioned || Provisioned);

    internal static AppxRemoval Retry(AppliedItemRecord initial, AppxItemState now) =>
        new(initial.CurrentUserRemoved && now.CurrentUserInstalled,
            initial.ProvisionedRemoved && now.ProvisionedInstalled);
}
