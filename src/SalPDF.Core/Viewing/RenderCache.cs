// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using SalPDF.Engine;

namespace SalPDF.Core.Viewing;

/// <summary>
/// Rendered pages kept for reuse, least recently used first out, within a byte budget, so paging back and forth does
/// not render again while memory stays bounded however long the document is. Thread-safe. Cached bitmaps are shared:
/// callers must not modify their pixels.
/// </summary>
public sealed class RenderCache
{
    private readonly object _lock = new();
    private readonly Dictionary<(int Page, double Dpi), LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _recency = []; // most recently used first

    public RenderCache(long budgetBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(budgetBytes);
        BudgetBytes = budgetBytes;
    }

    public long BudgetBytes { get; }

    private long _sizeBytes;

    public long SizeBytes
    {
        get { lock (_lock) return _sizeBytes; }
    }

    public int Count
    {
        get { lock (_lock) return _entries.Count; }
    }

    public bool TryGet(int pageIndex, double dpi, [MaybeNullWhen(false)] out PdfBitmap bitmap)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue((pageIndex, dpi), out var node))
            {
                _recency.Remove(node);
                _recency.AddFirst(node);
                bitmap = node.Value.Bitmap;
                return true;
            }
        }
        bitmap = null;
        return false;
    }

    public bool Contains(int pageIndex, double dpi)
    {
        lock (_lock) return _entries.ContainsKey((pageIndex, dpi));
    }

    /// <summary>Stores a bitmap, evicting the least recently used ones. A bitmap larger than the whole budget is not kept.</summary>
    public void Add(int pageIndex, double dpi, PdfBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var size = (long)bitmap.Stride * bitmap.Height;
        lock (_lock)
        {
            if (_entries.TryGetValue((pageIndex, dpi), out var existing)) RemoveNode(existing);
            if (size > BudgetBytes) return;
            while (_sizeBytes + size > BudgetBytes && _recency.Last is { } oldest) RemoveNode(oldest);
            _entries[(pageIndex, dpi)] = _recency.AddFirst(new Entry(pageIndex, dpi, bitmap, size));
            _sizeBytes += size;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _recency.Clear();
            _sizeBytes = 0;
        }
    }

    private void RemoveNode(LinkedListNode<Entry> node)
    {
        _recency.Remove(node);
        _entries.Remove((node.Value.Page, node.Value.Dpi));
        _sizeBytes -= node.Value.Size;
    }

    private sealed record Entry(int Page, double Dpi, PdfBitmap Bitmap, long Size);
}
