namespace Melotag.Droid;

using Android.Content;
using Android.Provider;
using AndroidUri = Android.Net.Uri;

/// <summary>SAF 目录树枚举。所有查询都在后台线程调用。</summary>
internal static class SafTree
{
    private static readonly string[] Projection =
    [
        DocumentsContract.Document.ColumnDocumentId,
        DocumentsContract.Document.ColumnDisplayName,
        DocumentsContract.Document.ColumnMimeType,
        DocumentsContract.Document.ColumnSize,
        DocumentsContract.Document.ColumnLastModified,
        DocumentsContract.Document.ColumnFlags,
    ];

    /// <summary>递归枚举目录树下的文件（含子目录）。</summary>
    public static IReadOnlyList<SafDocument> Enumerate(ContentResolver resolver, AndroidUri treeUri, Func<string, bool>? filter)
    {
        const int maxDocuments = 10000;
        var results = new List<SafDocument>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(DocumentsContract.GetTreeDocumentId(treeUri)!);

        while (stack.Count > 0 && results.Count < maxDocuments)
        {
            var parentId = stack.Pop();
            if (!visited.Add(parentId)) continue;

            QueryChildren(resolver, treeUri, parentId, filter, results, stack, maxDocuments);
        }

        return results;
    }

    /// <summary>枚举某个目录的直接子文件。</summary>
    public static IReadOnlyList<SafDocument> EnumerateChildren(ContentResolver resolver, AndroidUri treeUri, string parentId)
    {
        var results = new List<SafDocument>();
        QueryChildren(resolver, treeUri, parentId, filter: null, results, directories: null, maxDocuments: 10000);
        return results;
    }

    private static void QueryChildren(
        ContentResolver resolver,
        AndroidUri treeUri,
        string parentId,
        Func<string, bool>? filter,
        List<SafDocument> results,
        Stack<string>? directories,
        int maxDocuments)
    {
        Android.Database.ICursor? cursor;
        try
        {
            var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentId)!;
            cursor = resolver.Query(childrenUri, Projection, null, null, null);
        }
        catch
        {
            // 部分 provider 不支持子文档查询或临时失败：当作空目录，不让预览/导入崩溃。
            return;
        }
        using var ownedCursor = cursor;
        if (ownedCursor is null) return;

        var idIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
        var nameIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
        var mimeIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);
        var sizeIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnSize);
        var modifiedIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnLastModified);
        var flagsIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnFlags);

        while (results.Count < maxDocuments && ownedCursor.MoveToNext())
        {
            var docId = idIndex >= 0 ? ownedCursor.GetString(idIndex) : null;
            if (string.IsNullOrEmpty(docId)) continue;

            var mime = mimeIndex >= 0 ? ownedCursor.GetString(mimeIndex) : null;
            if (mime == DocumentsContract.Document.MimeTypeDir)
            {
                directories?.Push(docId!);
                continue;
            }

            var name = nameIndex >= 0 ? ownedCursor.GetString(nameIndex) : null;
            if (string.IsNullOrWhiteSpace(name)) continue;

            if (filter is not null && !filter(Path.GetExtension(name)))
                continue;

            var size = sizeIndex >= 0 && !ownedCursor.IsNull(sizeIndex) ? ownedCursor.GetLong(sizeIndex) : 0;
            var modified = modifiedIndex >= 0 && !ownedCursor.IsNull(modifiedIndex) ? ownedCursor.GetLong(modifiedIndex) : 0;
            var flags = flagsIndex >= 0 && !ownedCursor.IsNull(flagsIndex)
                ? (DocumentContractFlags)ownedCursor.GetInt(flagsIndex)
                : default;

            results.Add(new SafDocument(
                DocumentsContract.BuildDocumentUriUsingTree(treeUri, docId!)!,
                docId!,
                name!,
                size,
                modified,
                flags.HasFlag(DocumentContractFlags.SupportsWrite),
                flags.HasFlag(DocumentContractFlags.SupportsRename),
                treeUri));
        }
    }
}
