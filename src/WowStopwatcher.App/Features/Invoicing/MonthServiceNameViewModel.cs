using WowStopwatcher.Core.Invoicing;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>One editable service name in the "Services" card of Invoice details (this month's copy only; read-only when the invoice is sent).</summary>
public sealed class MonthServiceNameViewModel
{
    internal MonthServiceNameViewModel(
        InvoicingService service, string companyId, CompanyService stored, bool isReadOnly, Action<MonthServiceNameViewModel> edited)
    {
        Id = stored.Id;
        Field = new ServiceNameFieldViewModel(
            service, companyId, Loc.T("invoicing.details.services.name"), stored.Name, stored.Kind, isReadOnly, () => edited(this));
    }

    /// <summary>The service id.</summary>
    public string Id { get; }

    /// <summary>The name and kind editor.</summary>
    public ServiceNameFieldViewModel Field { get; }
}
