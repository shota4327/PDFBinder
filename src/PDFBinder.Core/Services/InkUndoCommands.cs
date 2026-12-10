using System.Windows.Ink;
using System.Windows.Input;
using PDFBinder.Core.Models;

namespace PDFBinder.Core.Services;

/// <summary>
/// 特定のPDFページに対する手書きインク操作を表すアンドゥ可能コマンドのインターフェース
/// </summary>
public interface IInkUndoableCommand : IUndoableCommand
{
    /// <summary>操作対象となるPDFページ</summary>
    PdfPageModel TargetPage { get; }
}

/// <summary>
/// 手書きストロークの追加を元に戻す/やり直すコマンド
/// </summary>
public class AddStrokeCommand : IInkUndoableCommand
{
    private readonly Stroke _stroke;

    /// <inheritdoc/>
    public PdfPageModel TargetPage { get; }

    /// <inheritdoc/>
    public string Description { get; }

    /// <summary>
    /// コンストラクタ
    /// </summary>
    public AddStrokeCommand(PdfPageModel targetPage, Stroke stroke, string description = "手書きの描画")
    {
        TargetPage = targetPage ?? throw new ArgumentNullException(nameof(targetPage));
        _stroke = stroke ?? throw new ArgumentNullException(nameof(stroke));
        Description = string.IsNullOrWhiteSpace(description) ? "手書きの描画" : description;
    }

    /// <inheritdoc/>
    public void Execute()
    {
        if (!TargetPage.InkStrokes.Contains(_stroke))
        {
            TargetPage.InkStrokes.Add(_stroke);
        }
    }

    /// <inheritdoc/>
    public void Undo()
    {
        TargetPage.InkStrokes.Remove(_stroke);
    }
}

/// <summary>
/// ページ全体のストロークコレクションを置換（全体消し・部分消し・選択削除等）するコマンド
/// </summary>
public class ReplacePageStrokesCommand : IInkUndoableCommand
{
    private readonly List<Stroke> _beforeStrokes;
    private readonly List<Stroke> _afterStrokes;

    /// <inheritdoc/>
    public PdfPageModel TargetPage { get; }

    /// <inheritdoc/>
    public string Description { get; }

    /// <summary>
    /// コンストラクタ
    /// </summary>
    public ReplacePageStrokesCommand(
        PdfPageModel targetPage,
        IEnumerable<Stroke> beforeStrokes,
        IEnumerable<Stroke> afterStrokes,
        string description)
    {
        TargetPage = targetPage ?? throw new ArgumentNullException(nameof(targetPage));
        _beforeStrokes = beforeStrokes?.ToList() ?? throw new ArgumentNullException(nameof(beforeStrokes));
        _afterStrokes = afterStrokes?.ToList() ?? throw new ArgumentNullException(nameof(afterStrokes));
        Description = string.IsNullOrWhiteSpace(description) ? "ストロークの編集" : description;
    }

    /// <inheritdoc/>
    public void Execute() => ApplyStrokes(_afterStrokes);

    /// <inheritdoc/>
    public void Undo() => ApplyStrokes(_beforeStrokes);

    private void ApplyStrokes(List<Stroke> target)
    {
        TargetPage.InkStrokes.Clear();
        if (target.Count > 0)
        {
            TargetPage.InkStrokes.Add(new StrokeCollection(target));
        }
    }
}

/// <summary>
/// 選択ツールによる移動・リサイズ前後のストローク状態スナップショット
/// </summary>
public sealed record StrokeTransformSnapshot(
    Stroke Stroke,
    StylusPointCollection BeforePoints,
    DrawingAttributes BeforeAttributes,
    StylusPointCollection AfterPoints,
    DrawingAttributes AfterAttributes);

/// <summary>
/// 選択中ストロークの移動・サイズ変更を元に戻す/やり直すコマンド
/// </summary>
public class TransformStrokesCommand : IInkUndoableCommand
{
    private readonly List<StrokeTransformSnapshot> _snapshots;

    /// <inheritdoc/>
    public PdfPageModel TargetPage { get; }

    /// <inheritdoc/>
    public string Description { get; }

    /// <summary>
    /// コンストラクタ
    /// </summary>
    public TransformStrokesCommand(
        PdfPageModel targetPage,
        IEnumerable<StrokeTransformSnapshot> snapshots,
        string description)
    {
        TargetPage = targetPage ?? throw new ArgumentNullException(nameof(targetPage));
        _snapshots = snapshots?.ToList() ?? throw new ArgumentNullException(nameof(snapshots));
        Description = string.IsNullOrWhiteSpace(description) ? "ストロークの変形" : description;
    }

    /// <inheritdoc/>
    public void Execute() => ApplyState(isAfter: true);

    /// <inheritdoc/>
    public void Undo() => ApplyState(isAfter: false);

    private void ApplyState(bool isAfter)
    {
        foreach (var snapshot in _snapshots)
        {
            var points = isAfter ? snapshot.AfterPoints : snapshot.BeforePoints;
            var attributes = isAfter ? snapshot.AfterAttributes : snapshot.BeforeAttributes;
            snapshot.Stroke.StylusPoints = points.Clone();
            snapshot.Stroke.DrawingAttributes = attributes.Clone();
        }

        TargetPage.IsModified = true;
        TargetPage.IsThumbnailDirty = true;
    }
}
