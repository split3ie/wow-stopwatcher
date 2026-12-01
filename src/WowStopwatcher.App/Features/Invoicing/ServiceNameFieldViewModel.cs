using CommunityToolkit.Mvvm.ComponentModel;
using WowStopwatcher.Core.Invoicing;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>
/// One editable service name (a company service, a default name, or this month's copy of one): static text with <c>{{alias}}</c> markers or a script,
/// like a placeholder row. The script is edited in the script editor popup; the result is shown under the field.
/// </summary>
public sealed partial class ServiceNameFieldViewModel : ObservableObject
{
    private readonly Action _edited;
    private readonly InvoicingService _service;
    private readonly string _companyId;
    private readonly string _title;

    internal ServiceNameFieldViewModel(
        InvoicingService service,
        string companyId,
        string title,
        string name,
        PlaceholderKind kind,
        bool isReadOnly,
        Action edited)
    {
        _service = service;
        _companyId = companyId;
        _title = title;
        _name = name;
        _kind = kind == PlaceholderKind.Script ? PlaceholderKind.Script : PlaceholderKind.Static;
        _isReadOnly = isReadOnly;
        _edited = edited;
        Label = title;
    }

    /// <summary>The accessible name of the field.</summary>
    public string Label { get; }

    /// <summary>The text, or the script code when <see cref="Kind"/> is <see cref="PlaceholderKind.Script"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatic))]
    [NotifyPropertyChangedFor(nameof(IsScript))]
    [NotifyPropertyChangedFor(nameof(KindIndex))]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private PlaceholderKind _kind;

    /// <summary>True when the name cannot be changed (a sent invoice).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool _isReadOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _resultText = string.Empty;

    [ObservableProperty]
    private bool _resultIsError;

    public bool IsStatic => Kind == PlaceholderKind.Static;

    public bool IsScript => Kind == PlaceholderKind.Script;

    public bool IsEditable => !IsReadOnly;

    public bool HasResult => ResultText.Length > 0;

    /// <summary>The final name for read-only display: the resolved result when there is one (script, or static text with markers), otherwise the plain text.</summary>
    public string DisplayText => IsScript || HasResult ? ResultText : Name;

    /// <summary>0 for static text, 1 for a script (the index in the source list).</summary>
    public int KindIndex
    {
        get => (int)Kind;
        set
        {
            // The list can send -1 while an item is hidden or the selection is being replaced.
            if (value is 0 or 1)
            {
                Kind = (PlaceholderKind)value;
            }
        }
    }

    /// <summary>Shows how the name resolves: a script's result or error, or the text with its markers replaced. Plain static text without markers shows nothing.</summary>
    internal void ShowResult(PlaceholderResult? result)
    {
        if (result is null || (IsStatic && !Name.Contains("{{", StringComparison.Ordinal)))
        {
            ResultText = string.Empty;
            ResultIsError = false;
            return;
        }

        ResultIsError = !result.IsOk;
        ResultText = result.IsOk ? result.Value ?? string.Empty : InvoicingMessages.Script(result.ErrorCode, result.Error);
    }

    /// <summary>Makes the view model of the script editor popup; Save writes the draft to <see cref="Name"/> unless the field is read-only.</summary>
    internal ScriptEditorDialogViewModel CreateScriptEditor(Action close) =>
        new(_title, Name, RenderDraftAsync, script =>
        {
            if (!IsReadOnly)
            {
                Name = script;
            }
        }, close);

    /// <summary>Runs a draft script for the sample invoice without saving it. Returns the text to show and whether it is an error.</summary>
    private async Task<(string Text, bool IsError)> RenderDraftAsync(string script)
    {
        var hours = _service.GetDefaultSampleHours(_companyId);
        try
        {
            var result = await Task.Run(() => _service.RenderServiceNameForSample(_companyId, hours, script, PlaceholderKind.Script));
            return result.IsOk
                ? (result.Value ?? string.Empty, false)
                : (InvoicingMessages.Script(result.ErrorCode, result.Error), true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            return (ex.Message, true);
        }
    }

    partial void OnNameChanged(string value) => _edited();

    partial void OnKindChanged(PlaceholderKind value) => _edited();
}
