// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core;
using Xunit;

namespace SalPDF.Core.Tests;

public sealed class ProductVersionTests
{
    [Theory]
    [InlineData("0.29.0", "0.29")]
    [InlineData("0.29.1", "0.29.1")]
    [InlineData("0.29.0-ci.26", "0.29")]
    [InlineData("0.29.0-ci.26+3f2a9c1", "0.29")]
    [InlineData("0.29.1-ci.30", "0.29.1")]
    [InlineData("0.30.0-beta.1", "0.30")]
    [InlineData("0.28.0", "0.28")]
    [InlineData("1.0", "1.0")]
    [InlineData(null, "?")]
    [InlineData("", "?")]
    public void Display_IsTheReleaseNumberOnly(string? informational, string expected) =>
        Assert.Equal(expected, ProductVersion.Display(informational));

    [Theory]
    [InlineData("0.29.0-ci.28+3f2a9c1", "0.29.0-ci.28", true)]
    [InlineData("0.29.0", "0.29.0", false)]
    [InlineData(null, "?", false)]
    public void Full_KeepsTheBuild_WithoutTheCommit(string? informational, string full, bool prerelease)
    {
        Assert.Equal(full, ProductVersion.Full(informational));
        Assert.Equal(prerelease, ProductVersion.IsPrerelease(informational));
    }
}
