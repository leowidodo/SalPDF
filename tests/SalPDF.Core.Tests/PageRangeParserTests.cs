// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core;
using Xunit;

namespace SalPDF.Core.Tests;

public sealed class PageRangeParserTests
{
    [Fact]
    public void ParseGroups_ConvertsToZeroBasedGroups()
    {
        var result = PageRangeParser.ParseGroups("1-3, 5, 7-8", 8);
        Assert.Equal([0, 1, 2], result[0]);
        Assert.Equal([4], result[1]);
        Assert.Equal([6, 7], result[2]);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" , ")]
    [InlineData("0-2")]
    [InlineData("4-2")]
    [InlineData("1-9")]
    [InlineData("abc")]
    [InlineData("1-2-3")]
    [InlineData("+1")]
    [InlineData("١")] // non-ASCII digits are rejected
    public void ParseGroups_RejectsInvalidInput(string value) =>
        Assert.ThrowsAny<ArgumentException>(() => PageRangeParser.ParseGroups(value, 8));
}
