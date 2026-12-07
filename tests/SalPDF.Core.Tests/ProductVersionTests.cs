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
    [InlineData("0.29.0-ci.26", "0.29 (build 26)")]
    [InlineData("0.29.0-ci.26+3f2a9c1", "0.29 (build 26)")]
    [InlineData("0.30.0-beta.1", "0.30 (beta.1)")]
    [InlineData("0.28.0", "0.28")]
    [InlineData("1.0", "1.0")]
    [InlineData(null, "?")]
    [InlineData("", "?")]
    public void Display_ReadsLike028(string? informational, string expected) =>
        Assert.Equal(expected, ProductVersion.Display(informational));
}
