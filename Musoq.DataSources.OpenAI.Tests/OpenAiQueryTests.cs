using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Musoq.DataSources.OpenAI.Tests.Components;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;
using OpenAI.Chat;

namespace Musoq.DataSources.OpenAI.Tests;

[TestClass]
public class OpenAiQueryTests
{
    static OpenAiQueryTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void WhenCallingIsContentAbout_ShouldBeTrue()
    {
        const string script = "select IsContentAbout('abc', 'abc') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "yes");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual(true, table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingIsContentAbout_ShouldBeFalse()
    {
        const string script = "select IsContentAbout('abc', 'abc') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "no");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual(false, table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingSentiment_ShouldBePositive()
    {
        const string script = "select Sentiment('abc') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "POSITIVE");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("POSITIVE", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingSentiment_ShouldBeNegative()
    {
        const string script = "select Sentiment('abc') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "NEGATIVE");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("NEGATIVE", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingSentiment_ShouldBeNeutral()
    {
        const string script = "select Sentiment('abc') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "NEUTRAL");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("NEUTRAL", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingSentiment_ShouldBeUnknown()
    {
        const string script = "select Sentiment('abc') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "UNKNOWN");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("UNKNOWN", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingSummarizeContent_ShouldBeSummarized()
    {
        const string script = "select SummarizeContent('abc') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "summarized");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("summarized", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingTranslateContent_ShouldBeTranslated()
    {
        const string script = "select TranslateContent('abc', 'en', 'pl') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "translated");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("translated", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingEntities_ShouldExtractEntities()
    {
        const string script = "select e.Value from openai.gpt() source cross apply Entities('abc') e";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "{ \"entities\": [\"a\", \"b\", \"c\"] }");
        var table = vm.Run();

        CollectionAssert.AreEquivalent(new[] { "a", "b", "c" }, table.Select(row => row.ReadValue(0)).ToArray());
    }

    [TestMethod]
    public void WhenCallingLlmPerform_ShouldDoWhateverInstructedFor()
    {
        const string script =
            "select LlmPerform('extract email from text', 'example email is me@you.com and here is something else') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "me@you.com");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("me@you.com", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingDescribeImage_ShouldReturnImageDescription()
    {
        const string script =
            "select DescribeImage('/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFQEBAQAAAAAAAAAAAAAAAAAAAAX/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwCdABmX/9k=') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "image description");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("image description", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingAskImage_ShouldReturnResponse()
    {
        const string script =
            "select AskImage('what color is the water in the picture?', '/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFQEBAQAAAAAAAAAAAAAAAAAAAAX/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwCdABmX/9k=') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "dirty blue");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("dirty blue", table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCallingIsQuestionApplicableToImage_ShouldReturnResponse()
    {
        const string script =
            "select IsQuestionApplicableToImage('does it contain plane in the background?', '/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFQEBAQAAAAAAAAAAAAAAAAAAAAX/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwCdABmX/9k=') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, "{ \"result\": true }");
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual(true, table[0].ReadValue(0));
    }

    [DataTestMethod]
    [DataRow("CountTokens")]
    [DataRow("CountModelTokens")]
    public void WhenCountingTokens_ShouldReturnTokenCount(string function)
    {
        var script = $"select {function}('Hello world!') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, string.Empty);
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual(3, table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCountingTokensForCl100k_base_ShouldReturnTokenCount()
    {
        const string script = "select CountTokens('cl100k_base', 'Hello world!') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, string.Empty);
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual(3, table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCountingTokensForP50k_base_ShouldReturnTokenCount()
    {
        const string script = "select CountTokens('p50k_base', 'Hello world!') from openai.gpt()";

        using var vm = CreateAndRunVirtualMachineWithResponse(script, string.Empty);
        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual(3, table[0].ReadValue(0));
    }

    private static CompiledQuery CreateAndRunVirtualMachineWithResponse(string script, string response)
    {
        return InstanceCreatorHelpers.CompileForExecution(
            script,
            Guid.NewGuid().ToString(),
            new TestsOpenAiSchemaProvider(CreateOpenAiApiMock(response).Object),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }

    private static Mock<IOpenAiApi> CreateOpenAiApiMock(string response)
    {
        var mockOpenAiApi = new Mock<IOpenAiApi>();

        mockOpenAiApi.Setup(x => x.GetCompletionAsync(It.IsAny<OpenAiEntity>(), It.IsAny<IList<ChatMessage>>()))
            .ReturnsAsync(new CompletionResponse(response));
        return mockOpenAiApi;
    }
}
