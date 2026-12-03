using System.Text.Json;
using SBOMViewer.Blazor.Models;

namespace SBOMViewer.Blazor.Services;

/// <param name="chatState">
/// Scan results describe one document, so they are reset here whenever the document changes —
/// no caller has to remember to. Optional so the state can be built on its own in tests.
/// </param>
public class SbomState(ChatState? chatState = null)
{
    public event Action? OnChange;

    private JsonDocument? _document;
    public JsonDocument? Document
    {
        get => _document;
        set
        {
            _document?.Dispose();
            _document = value;
            NotifyStateChanged();
        }
    }

    public SchemaNode? Schema { get; set; }
    public SbomFormat? DetectedFormat { get; set; }
    public string? FileName { get; set; }

    /// <summary>
    /// True while the bundled demo document is open, so the viewer can label it and nobody
    /// mistakes demo data for their own. Assigned by <see cref="Load"/>.
    /// </summary>
    public bool IsSample { get; private set; }

    /// <summary>
    /// The recents entry this document belongs to; scan history is stored against it. Null for the
    /// sample and for viewer/compare hand-offs, which therefore get no history.
    /// </summary>
    public long? RecentId { get; private set; }

    /// <summary>
    /// One-shot: the user clicked Re-check on the landing page, so the viewer starts a scan once
    /// it has rendered. Consumed (reset) by the viewer.
    /// </summary>
    public bool ScanOnOpen { get; set; }

    /// <summary>
    /// The one way to open a document. Every field is assigned on every call — so a real file
    /// opened after the demo cannot inherit its label — and <see cref="Document"/> goes last,
    /// because assigning it is what notifies subscribers.
    /// </summary>
    public void Load(SbomLoadResult result, bool isSample = false, bool scanOnOpen = false)
    {
        if (!result.Success) return;

        // First, while the previous document is still in place: clearing notifies subscribers too.
        chatState?.ClearVulnerabilities();

        Schema         = result.Schema;
        DetectedFormat = result.Format;
        FileName       = result.FileName;
        IsSample       = isSample;
        RecentId       = isSample ? null : result.RecentId;
        ScanOnOpen     = scanOnOpen;
        Document       = result.Document;
    }

    public void Clear()
    {
        _document?.Dispose();
        _document = null;
        Schema = null;
        DetectedFormat = null;
        FileName = null;
        IsSample = false;
        RecentId = null;
        ScanOnOpen = false;
        chatState?.ClearVulnerabilities();
        NotifyStateChanged();
    }

    private void NotifyStateChanged() => OnChange?.Invoke();
}
