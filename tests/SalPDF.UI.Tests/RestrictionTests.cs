// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Headless.XUnit;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>Protect → no copy / no print: honoured when opened, lifted only by the permissions password.</summary>
public sealed class RestrictionTests
{
    private const string PermissionsPassword = "Izin-Rahasia-2026!";

    [AvaloniaFact]
    public async Task RestrictedFile_ForbidsCopyAndPrint_UntilThePermissionsPasswordIsGiven()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var engine = new FakeEngine(2) { Restricted = PdfPermissions.Modify | PdfPermissions.Annotate, PermissionsPassword = PermissionsPassword };
        var (_, viewModel) = Show(() => engine, ui);
        await viewModel.OpenPathAsync(temp.File("locked.pdf"));
        var document = viewModel.SelectedDocument!;
        Assert.Equal(Strings.NoticeNoCopyNoPrint, viewModel.Status);
        Assert.True(document.RemoveRestrictionCommand.CanExecute(null));

        // Copying and printing say why they do nothing.
        await document.PrintCommand.ExecuteAsync(null);
        Assert.Equal(Strings.PrintForbidden, ui.Messages[^1]);
        await document.ExtractTextCommand.ExecuteAsync(null);
        Assert.Equal(Strings.CopyForbidden, ui.Messages[^1]);

        // Removing the restriction asks for the permissions password, again after a wrong one.
        ui.Passwords.Enqueue("salah");
        ui.Passwords.Enqueue(PermissionsPassword);
        await document.RemoveRestrictionCommand.ExecuteAsync(null);
        var prompts = ui.Dialogs.OfType<OpenPasswordDialogViewModel>().Select(d => d.Prompt).ToList();
        Assert.Equal([Strings.PermissionsPasswordPrompt, Strings.PermissionsPasswordWrong], prompts);
        Assert.True(document.Session.Allows(PdfPermissions.All));
        Assert.False(document.Session.IsRestricted);
        Assert.Equal(Strings.StatusRestrictRemovedPending, document.Status);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Restrict_NeedsSomethingToForbid_AndAPassword()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (_, viewModel) = Show(() => new FakeEngine(1), ui);
        await viewModel.OpenPathAsync(temp.File("open.pdf"));
        var document = viewModel.SelectedDocument!;
        Assert.False(document.RemoveRestrictionCommand.CanExecute(null));

        ui.Dialog = d =>
        {
            var dialog = Assert.IsType<PasswordSecurityDialogViewModel>(d);
            Assert.True(dialog.IsRestriction);
            dialog.Password = dialog.Confirmation = PermissionsPassword;
            dialog.ForbidCopy = false;
            dialog.ForbidPrint = false;
            Assert.Equal(Strings.RestrictChooseOne, dialog.Problem);
            dialog.ForbidCopy = true;
            Assert.True(dialog.CanAccept);
            return true;
        };
        await document.RestrictCommand.ExecuteAsync(null);
        Assert.True(document.Session.IsRestricted);
        Assert.Equal(PdfPermissions.Print | PdfPermissions.Modify | PdfPermissions.Annotate, document.Session.Restriction!.Allowed);
        Assert.Equal(Strings.StatusRestrictPending, document.Status);
        Assert.True(document.Session.IsModified);
        await viewModel.DisposeAsync();
    }
}
