// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>Home/End go to the first and last page; every ribbon function has a shortcut.</summary>
public sealed class ShortcutTests
{
    [AvaloniaFact]
    public async Task HomeEnd_AndFunctionShortcuts()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { Dialog = _ => false };
        var (window, viewModel) = Show(() => new FakeEngine(5), ui);
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the first page");

        window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        await WaitUntilAsync(() => document.CurrentIndex == 4, $"End: the last page (now {document.CurrentIndex})");
        window.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);
        await WaitUntilAsync(() => document.CurrentIndex == 0, $"Home: the first page (now {document.CurrentIndex})");

        // Password security, watermark and the copy & print restriction open their dialogs.
        (PhysicalKey Key, Type Dialog)[] shortcuts =
        [
            (PhysicalKey.P, typeof(PasswordSecurityDialogViewModel)),
            (PhysicalKey.W, typeof(WatermarkDialogViewModel)),
            (PhysicalKey.L, typeof(PasswordSecurityDialogViewModel)),
        ];
        foreach (var (key, dialog) in shortcuts)
        {
            var before = ui.Dialogs.Count;
            window.KeyPressQwerty(key, RawInputModifiers.Control | RawInputModifiers.Shift);
            await WaitUntilAsync(() => ui.Dialogs.Count > before, $"Ctrl+Shift+{key}");
            Assert.IsType(dialog, ui.Dialogs[^1]);
        }
        Assert.True(((PasswordSecurityDialogViewModel)ui.Dialogs[^1]).IsRestriction);
        Dispatcher.UIThread.RunJobs();
        await viewModel.DisposeAsync();
    }
}
