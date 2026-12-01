using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFBinder.Core.Helpers;

namespace PDFBinder.Core.Models;

/// <summary>
/// 現在開いているPDFドキュメント全体を表現するモデルクラス
/// </summary>
public partial class PdfDocumentModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName))]
    private string? _filePath;

    [ObservableProperty]
    private bool _isModified;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName))]
    [NotifyPropertyChangedFor(nameof(IsImage))]
    private DocumentKind _documentKind = DocumentKind.Pdf;

    /// <summary>画像ドキュメントかどうか</summary>
    public bool IsImage => DocumentKind == DocumentKind.Image;

    /// <summary>元PDFファイル内にPDF Binder専用手書き注釈が含まれているかどうか</summary>
    public bool HasBinderInkAnnotations { get; set; }

    /// <summary>
    /// 自前手書き注釈を除去した描画用クリーンPDFバイト列。
    /// 自前手書き注釈が存在する場合（HasBinderInkAnnotations == true）のみ生成・保持され、存在しない場合は null です。
    /// </summary>
    public byte[]? CleanRenderBytes { get; set; }

    /// <summary>ドキュメント保存時に適用するパスワード（パスワード保護されている場合）</summary>
    public string? DocumentPassword { get; set; }

    /// <summary>元PDFのカタログ（/PageLayout）から読み取った初期ページ配置モード</summary>
    public PdfPageLayout InitialPageLayout { get; set; } = PdfPageLayout.Default;

    /// <summary>元PDFのビューワー設定（/ViewerPreferences /Direction）から読み取った綴じ方向</summary>
    public PdfReadingDirection ReadingDirection { get; set; } = PdfReadingDirection.LeftToRight;

    private readonly BulkObservableCollection<PdfPageModel> _pages = new();

    /// <summary>ドキュメント内の全ページコレクション</summary>
    public ObservableCollection<PdfPageModel> Pages => _pages;

    /// <summary>現在開いているファイル名（未保存時は名称未設定）</summary>
    public string FileName => string.IsNullOrEmpty(FilePath)
        ? (IsImage ? "名称未設定.png" : "名称未設定.pdf")
        : Path.GetFileName(FilePath);

    /// <summary>ページ数</summary>
    public int PageCount => Pages.Count;

    /// <summary>
    /// コンストラクタ
    /// </summary>
    public PdfDocumentModel()
    {
        Pages.CollectionChanged += OnPagesCollectionChanged;
    }

    private void OnPagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (PdfPageModel page in e.OldItems)
            {
                page.PropertyChanged -= OnPagePropertyChanged;
            }
        }

        if (e.NewItems != null)
        {
            foreach (PdfPageModel page in e.NewItems)
            {
                page.PropertyChanged += OnPagePropertyChanged;
            }
        }

        UpdatePageNumbers();
        IsModified = true;
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfPageModel.IsModified) && sender is PdfPageModel { IsModified: true })
        {
            IsModified = true;
        }
    }

    /// <summary>
    /// 全ページの表示用ページ番号（1始まり）を更新します。
    /// </summary>
    public void UpdatePageNumbers()
    {
        for (int i = 0; i < Pages.Count; i++)
        {
            Pages[i].PageNumber = i + 1;
        }
        OnPropertyChanged(nameof(PageCount));
    }

    /// <summary>
    /// ページを末尾に追加します。
    /// </summary>
    public void AddPage(PdfPageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        Pages.Add(page);
    }

    /// <summary>
    /// 任意の位置にページを挿入します。
    /// </summary>
    public void InsertPage(int index, PdfPageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (index < 0 || index > Pages.Count)
        {
            Pages.Add(page);
        }
        else
        {
            Pages.Insert(index, page);
        }
    }

    /// <summary>
    /// 複数のページを末尾に一括追加します（ページ番号更新および変更通知は1回のみ実行されます）。
    /// </summary>
    public void AddPagesRange(IEnumerable<PdfPageModel> pages)
    {
        var pageList = ValidateAndMaterializePages(pages);
        if (pageList.Count == 0)
        {
            return;
        }

        foreach (var page in pageList)
        {
            page.PropertyChanged += OnPagePropertyChanged;
        }

        _pages.AddRange(pageList);
    }

    /// <summary>
    /// 複数のページを任意の位置に一括挿入します（ページ番号更新および変更通知は1回のみ実行されます）。
    /// </summary>
    public void InsertPagesRange(int index, IEnumerable<PdfPageModel> pages)
    {
        var pageList = ValidateAndMaterializePages(pages);
        if (pageList.Count == 0)
        {
            return;
        }

        int targetIndex = (index < 0 || index > _pages.Count) ? _pages.Count : index;
        foreach (var page in pageList)
        {
            page.PropertyChanged += OnPagePropertyChanged;
        }

        _pages.InsertRange(targetIndex, pageList);
    }

    /// <summary>
    /// 指定された複数ページをドキュメントから一括削除します（ページ番号更新および変更通知は1回のみ実行されます）。
    /// </summary>
    /// <returns>実際に削除されたページ数</returns>
    public int RemovePagesRange(IEnumerable<PdfPageModel> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var targetSet = new HashSet<PdfPageModel>(pages);
        if (targetSet.Count == 0 || _pages.Count == 0)
        {
            return 0;
        }

        var targetsToRemove = new List<PdfPageModel>();
        foreach (var page in _pages)
        {
            if (targetSet.Contains(page))
            {
                page.PropertyChanged -= OnPagePropertyChanged;
                targetsToRemove.Add(page);
            }
        }

        if (targetsToRemove.Count == 0)
        {
            return 0;
        }

        return _pages.RemoveRange(targetsToRemove);
    }

    /// <summary>
    /// ドキュメント内の全ページを指定されたページ一覧で一括置換します（ページ番号更新および変更通知は1回のみ実行されます）。
    /// </summary>
    public void ReplaceAllPages(IEnumerable<PdfPageModel> pages)
    {
        var pageList = ValidateAndMaterializePages(pages);

        foreach (var existing in _pages)
        {
            existing.PropertyChanged -= OnPagePropertyChanged;
        }

        foreach (var page in pageList)
        {
            page.PropertyChanged += OnPagePropertyChanged;
        }

        _pages.ReplaceAll(pageList);
    }

    /// <summary>
    /// ページ一覧の null 検証を行いリストとして実体化します。
    /// </summary>
    private static List<PdfPageModel> ValidateAndMaterializePages(IEnumerable<PdfPageModel> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var pageList = new List<PdfPageModel>();
        foreach (var page in pages)
        {
            ArgumentNullException.ThrowIfNull(page);
            pageList.Add(page);
        }
        return pageList;
    }

    /// <summary>
    /// 指定したページをドキュメントから削除します。
    /// </summary>
    public bool RemovePage(PdfPageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return Pages.Remove(page);
    }

    /// <summary>
    /// ページの並び順を変更（移動）します。
    /// </summary>
    public void MovePage(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= Pages.Count ||
            newIndex < 0 || newIndex >= Pages.Count ||
            oldIndex == newIndex)
        {
            return;
        }

        Pages.Move(oldIndex, newIndex);
    }

    /// <summary>
    /// ドキュメントおよび全ページの変更状態（未保存フラグおよびサムネイル更新フラグ）を初期化します。
    /// </summary>
    public void ResetModifiedState()
    {
        IsModified = false;
        foreach (var page in Pages)
        {
            page.IsModified = false;
            page.IsThumbnailDirty = false;
        }
    }

    /// <summary>
    /// ドキュメントをクリアします。
    /// </summary>
    public void Clear()
    {
        foreach (var page in Pages)
        {
            page.PropertyChanged -= OnPagePropertyChanged;
        }
        Pages.Clear();
        FilePath = null;
        InitialPageLayout = PdfPageLayout.Default;
        ReadingDirection = PdfReadingDirection.LeftToRight;
        ResetModifiedState();
    }
}
