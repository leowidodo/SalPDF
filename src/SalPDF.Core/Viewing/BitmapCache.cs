// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using SalPDF.Engine;

namespace SalPDF.Core.Viewing;

/// <summary>
/// Bitmaps kept for reuse under any key, least recently used first out, within a byte budget. Thread-safe. Cached
/// bitmaps are shared: callers must not modify their pixels.
/// </summary>
public sealed class BitmapCache<TKey> where TKey : notnull
{
    private readonly object _lock = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, PdfBitmap Bitmap, long Size)>> _entries = [];
    private readonly LinkedList<(TKey Key, PdfBitmap Bitmap, long Size)> _recency = []; // most recently used first
    private long _sizeBytes;

    public BitmapCache(long budgetBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(budgetBytes);
        BudgetBytes = budgetBytes;
    }

    public long BudgetBytes { get; }

    public long SizeBytes
    {
        get { lock (_lock) return _sizeBytes; }
    }

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out PdfBitmap bitmap)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var node))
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

    /// <summary>Stores a bitmap, evicting the least recently used ones. A bitmap larger than the whole budget is not kept.</summary>
    public void Add(TKey key, PdfBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var size = (long)bitmap.Stride * bitmap.Height;
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var existing)) Remove(existing);
            if (size > BudgetBytes) return;
            while (_sizeBytes + size > BudgetBytes && _recency.Last is { } oldest) Remove(oldest);
            _entries[key] = _recency.AddFirst((key, bitmap, size));
            _sizeBytes += size;
        }
    }

    public void RemoveWhere(Func<TKey, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        lock (_lock)
            foreach (var node in _entries.Values.Where(n => predicate(n.Value.Key)).ToList()) Remove(node);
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

    private void Remove(LinkedListNode<(TKey Key, PdfBitmap Bitmap, long Size)> node)
    {
        _recency.Remove(node);
        _entries.Remove(node.Value.Key);
        _sizeBytes -= node.Value.Size;
    }
}
