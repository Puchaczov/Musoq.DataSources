using System;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Search.Components.Many;

namespace Musoq.DataSources.Search.Tests.Components.Many;

[TestClass]
public sealed class SearchRegexPrefixTests
{
    [TestMethod]
    public void RequiredPrefixes_ShouldNeverRejectMatchingRecords()
    {
        foreach (var head in new[] { "abc", "Alpha123", "ab", "école", "^start", "a.b" })
        foreach (var suffix in new[] { "", "|other", "(?i)tail", "?", "*", "{0,3}", "+", @"\s+z", "[ab]?" })
        {
            var pattern = head + suffix;
            var prefix = SearchManyMixedPlan.RequiredPrefix(pattern);
            var regex = new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
            foreach (var input in new[] { head, head[..^1], head + " z", "other", head + "TAIL", "start", "azb" })
                if (regex.IsMatch(input) && prefix is not null)
                    Assert.IsTrue(input.Contains(prefix, StringComparison.Ordinal), $"{pattern} rejected {input}");
        }

        Assert.AreEqual("Alpha", SearchManyMixedPlan.RequiredPrefix(@"Alpha\s+"));
        Assert.IsNull(SearchManyMixedPlan.RequiredPrefix("Alpha|Beta"));
    }
}
