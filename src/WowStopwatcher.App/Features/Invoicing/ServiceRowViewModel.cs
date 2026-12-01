using CommunityToolkit.Mvvm.Input;
using WowStopwatcher.Core.Invoicing;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>One service of a company in the company settings: an editable name (static text or script) and a delete button.</summary>
public sealed partial class ServiceRowViewModel
{
    private readonly CompanySettingsViewModel _owner;

    internal ServiceRowViewModel(CompanySettingsViewModel owner, InvoicingService service, string companyId, CompanyService stored)
    {
        _owner = owner;
        Id = stored.Id;
        Field = new ServiceNameFieldViewModel(
            service,
            companyId,
            Loc.T("invoicing.details.services.name"),
            stored.Name,
            stored.Kind,
            isReadOnly: false,
            owner.ServiceEdited);
        LastSavedName = stored.Name;
        LastSavedKind = Field.Kind;
    }

    /// <summary>The service id.</summary>
    internal string Id { get; }

    /// <summary>The name and kind editor.</summary>
    public ServiceNameFieldViewModel Field { get; }

    /// <summary>The name as stored, to know whether an edit is waiting.</summary>
    internal string LastSavedName { get; set; }

    /// <summary>The kind as stored, to know whether an edit is waiting.</summary>
    internal PlaceholderKind LastSavedKind { get; set; }

    [RelayCommand]
    private void Delete() => _owner.DeleteService(this);
}
