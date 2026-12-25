// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Runtime.Versioning;
using System.Xml.Linq;
using SalPDF.UI.Resources;
using Xunit;

namespace SalPDF.Desktop.Tests;

/// <summary>
/// The menu of Explorer in the Microsoft Store package (native code, native/explorer) is the one the installer's copy has
/// from the registry. packaging/test-msix.ps1 uses it in the installed package.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class StoreMenuTests
{
    /// <summary>The repository, from where the tests run: the source paths in a build on CI are not real ones.</summary>
    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "SalPDF.sln"))) return folder.FullName;
        throw new InvalidOperationException("SalPDF.sln not found above " + AppContext.BaseDirectory);
    }

    private static readonly (string Clsid, string Example)[] Kinds =
        [(StoreMenuProbe.Pdf, ".pdf"), (StoreMenuProbe.Office, ".docx"), (StoreMenuProbe.Pictures, ".png")];

    [Fact]
    public void Manifest_GivesEachFileTypeTheMenuOfItsKind()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Explorer exists on Windows only.");
        var manifest = XDocument.Load(Path.Combine(Root(), "packaging", "msix", "AppxManifest.xml"));
        var registered = manifest.Descendants().Where(e => e.Name.LocalName == "ItemType")
            .ToDictionary(e => e.Attribute("Type")!.Value, e => Assert.Single(e.Elements()).Attribute("Clsid")!.Value);
        var entries = ExplorerMenu.Entries.ToDictionary(t => t.Extension, t => t.Entries);
        Assert.Equal(entries.Keys.Order(), registered.Keys.Order());
        foreach (var (extension, clsid) in registered)
            Assert.Equal(entries[Kinds.Single(k => k.Clsid == clsid).Example], entries[extension]);
        Assert.Equal(Kinds.Select(k => k.Clsid), manifest.Descendants().Where(e => e.Name.LocalName == "Class").Select(e => e.Attribute("Id")!.Value));
    }

    [Fact]
    public void Menu_HasTheEntriesOfTheOtherOne_InTheSameOrder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Explorer exists on Windows only.");
        var dll = Path.Combine(Root(), "native", "build", "explorer-x64", "SalPDF.Explorer.dll");
        Assert.SkipUnless(File.Exists(dll) && Environment.Is64BitProcess, "native/build-explorer.ps1 was not run.");
        var before = Strings.Culture;
        Strings.Culture = CultureInfo.InvariantCulture; // no package here, so no texts in another language
        try
        {
            var entries = ExplorerMenu.Entries.ToDictionary(t => t.Extension, t => t.Entries);
            foreach (var (clsid, example) in Kinds)
            {
                StoreMenuEntry[] shown = [];
                var thread = new Thread(() => shown = StoreMenuProbe.Entries(clsid, dll, [], -1));
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
                Assert.Equal(entries[example].Select(e => (e.Text, e.LineAbove)), shown.Select(e => (e.Title, e.LineAbove)));
                Assert.Distinct(shown.Select(e => e.Name));
            }
        }
        finally
        {
            Strings.Culture = before;
        }
    }

    /// <summary>The menu looks its texts up under these names.</summary>
    [Fact]
    public void Texts_HaveEveryEntry()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Explorer exists on Windows only.");
        var source = File.ReadAllText(Path.Combine(Root(), "native", "explorer", "salpdf_explorer.c"));
        Assert.Contains(StoreMenuTexts.FileName, source, StringComparison.Ordinal);
        var lines = StoreMenuTexts.Content().Split('\n').Select(l => l.Split('=', 2)).ToDictionary(l => l[0], l => l[1]);
        Assert.All(lines.Keys, key => Assert.Contains($"L\"{key}\"", source, StringComparison.Ordinal));
        Assert.Equal(ExplorerMenu.Entries.SelectMany(t => t.Entries).Select(e => e.Text).Distinct().Order(), lines.Values.Order());
    }
}
