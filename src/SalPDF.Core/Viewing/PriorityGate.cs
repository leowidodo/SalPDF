// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Core.Viewing;

/// <summary>How urgent a render is: what is on screen goes before thumbnails and look-ahead.</summary>
public enum RenderPriority
{
    /// <summary>The visible page, text for selection or search, page sizes.</summary>
    Normal,

    /// <summary>Thumbnails and other work that may wait.</summary>
    Background,
}

/// <summary>
/// An async lock for one holder at a time where waiting <see cref="RenderPriority.Normal"/> work always goes before
/// waiting <see cref="RenderPriority.Background"/> work (first come, first served within a priority). A waiter that is
/// cancelled leaves the queue.
/// </summary>
public sealed class PriorityGate
{
    private readonly object _lock = new();
    private readonly LinkedList<TaskCompletionSource> _normal = [];
    private readonly LinkedList<TaskCompletionSource> _background = [];
    private bool _held;

    public async Task WaitAsync(RenderPriority priority, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LinkedListNode<TaskCompletionSource> node;
        lock (_lock)
        {
            if (!_held)
            {
                _held = true;
                return;
            }
            node = (priority == RenderPriority.Normal ? _normal : _background)
                .AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        using (cancellationToken.Register(() =>
        {
            lock (_lock)
            {
                if (node.List is null) return; // already handed the gate
                node.List.Remove(node);
            }
            node.Value.TrySetCanceled(cancellationToken);
        }))
        {
            await node.Value.Task.ConfigureAwait(false);
        }
    }

    public void Release()
    {
        TaskCompletionSource next;
        lock (_lock)
        {
            var queue = _normal.Count > 0 ? _normal : _background.Count > 0 ? _background : null;
            if (queue is null)
            {
                _held = false;
                return;
            }
            next = queue.First!.Value;
            queue.RemoveFirst();
        }
        next.SetResult(); // the gate passes straight to the next holder
    }
}
