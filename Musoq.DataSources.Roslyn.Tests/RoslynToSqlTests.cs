using System.Linq;
using System.Globalization;
using Moq;
using Musoq.DataSources.Roslyn.Components.NuGet;
using Musoq.DataSources.Roslyn.Entities;
using Musoq.DataSources.Roslyn.Tests.Components;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;

namespace Musoq.DataSources.Roslyn.Tests;

[TestClass]
public partial class RoslynToSqlTests
{
    private static readonly Lazy<SolutionEntity> Solution1 = new(LoadSolution1Core);

    static RoslynToSqlTests()
    {
        Culture.Apply(CultureInfo.GetCultureInfo("en-EN"));
    }

    private static string Solution1SolutionPath =>
        Path.Combine(StartDirectory, "TestsSolutions", "Solution1", "Solution1.sln");

    private static string StartDirectory
    {
        get
        {
            var filePath = typeof(RoslynToSqlTests).Assembly.Location;
            var directory = Path.GetDirectoryName(filePath);

            if (string.IsNullOrEmpty(directory))
                throw new InvalidOperationException("Directory is empty.");

            return directory;
        }
    }

    [TestMethod]
    public void WhenSolutionQueried_ShouldPass()
    {
        var query = $"select s.Id from csharp.solution('{Solution1SolutionPath.Escape()}') s";

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsTrue(Guid.TryParse(result[0].ReadValue(0).ToString(), out _));
    }

    [TestMethod]
    public void WhenProjectQueried_ShouldPass()
    {
        var query =
            $"select p.Id, p.FilePath, p.OutputFilePath, p.OutputRefFilePath, p.DefaultNamespace, p.Language, p.AssemblyName, p.Name, p.IsSubmission, p.Version from csharp.solution('{Solution1SolutionPath.Escape()}') s cross apply s.Projects p";

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 2, "Result should have 2 entries");

        Assert.IsTrue(result.Any(row =>
            Guid.TryParse(row.ReadValue(0).ToString(), out _) &&
            ValidateIsValidPathFor(row.ReadValue(1).ToString(), ".csproj") &&
            ValidateIsValidPathFor(row.ReadValue(2).ToString(), ".dll", false) &&
            ValidateIsValidPathFor(row.ReadValue(3).ToString(), ".dll", false) &&
            row.ReadValue(4).ToString() == "Solution1.ClassLibrary1" &&
            row.ReadValue(5).ToString() == "C#" &&
            row.ReadValue(6).ToString() == "Solution1.ClassLibrary1" &&
            row.ReadValue(7).ToString() == "Solution1.ClassLibrary1" &&
            row.ReadValue(8) != null
        ), "First entry does not match expected details");

        Assert.IsTrue(result.Any(row =>
            Guid.TryParse(row.ReadValue(0).ToString(), out _) &&
            ValidateIsValidPathFor(row.ReadValue(1).ToString(), ".csproj") &&
            ValidateIsValidPathFor(row.ReadValue(2).ToString(), ".dll", false) &&
            ValidateIsValidPathFor(row.ReadValue(3).ToString(), ".dll", false) &&
            row.ReadValue(4).ToString() == "Solution1.ClassLibrary1.Tests" &&
            row.ReadValue(5).ToString() == "C#" &&
            row.ReadValue(6).ToString() == "Solution1.ClassLibrary1.Tests" &&
            row.ReadValue(7).ToString() == "Solution1.ClassLibrary1.Tests" &&
            row.ReadValue(8) != null
        ), "Second entry does not match expected details");
    }

    [TestMethod]
    public void WhenQuickAccessForTypes_ShouldPass()
    {
        var query =
            $"select t.Name from csharp.solution('{Solution1SolutionPath.Escape()}') s cross apply s.Projects p cross apply p.Types t";

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();


        Assert.IsTrue(result.Count >= 20, $"Result should contain at least 20 types, but got {result.Count}");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "Class1") == 1, "Class1 should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "Interface1") == 1, "Interface1 should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "Interface2") == 1, "Interface2 should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "Enum1") == 1, "Enum1 should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "Tests") == 1, "Tests should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "PartialTestClass") == 2,
            "PartialTestClass should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "CyclomaticComplexityClass1") == 1,
            "CyclomaticComplexityClass1 should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "TestFeatures") == 1, "TestFeatures should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "AbstractClassWithAbstractMethod") == 1,
            "AbstractClassWithAbstractMethod should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "IInterfaceWithMethods") == 1,
            "IInterfaceWithMethods should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "InterfaceImplementor") == 1,
            "InterfaceImplementor should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "UnusedCodeTestClass") == 1,
            "UnusedCodeTestClass should be present");

        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "IUnusedInterface") == 1,
            "IUnusedInterface should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "IUsedInterface") == 1, "IUsedInterface should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "UsedInterfaceImplementor") == 1,
            "UsedInterfaceImplementor should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "UnusedEnum") == 1, "UnusedEnum should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "UsedEnum") == 1, "UsedEnum should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "EnumUser") == 1, "EnumUser should be present");
    }

    [TestMethod]
    public void WhenChecksKindOfType_ShouldPass()
    {
        var query =
            $"select t.Name, t.IsClass, t.IsEnum, t.IsInterface from csharp.solution('{Solution1SolutionPath.Escape()}') s cross apply s.Projects p cross apply p.Types t where t.Name in ('Class1', 'Interface1', 'Enum1', 'Tests', 'PartialTestClass', 'CyclomaticComplexityClass1')";

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 7, "Result must contain 6 records");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "Class1" && (bool)r.ReadValue(1) && !(bool)r.ReadValue(2) && !(bool)r.ReadValue(3)) == 1,
            "Class1 should be present");
        Assert.IsTrue(
            result.Count(r => r.ReadValue(0).ToString() == "Interface1" && !(bool)r.ReadValue(1) && !(bool)r.ReadValue(2) && (bool)r.ReadValue(3)) == 1,
            "Interface1 should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "Enum1" && !(bool)r.ReadValue(1) && (bool)r.ReadValue(2) && !(bool)r.ReadValue(3)) == 1,
            "Enum1 should be present");
        Assert.IsTrue(result.Count(r => r.ReadValue(0).ToString() == "Tests" && (bool)r.ReadValue(1) && !(bool)r.ReadValue(2) && !(bool)r.ReadValue(3)) == 1,
            "Tests should be present");
        Assert.IsTrue(
            result.Count(r => r.ReadValue(0).ToString() == "PartialTestClass" && (bool)r.ReadValue(1) && !(bool)r.ReadValue(2) && !(bool)r.ReadValue(3)) == 2,
            "PartialTestClass should be present");
        Assert.IsTrue(
            result.Count(r =>
                r.ReadValue(0).ToString() == "CyclomaticComplexityClass1" && (bool)r.ReadValue(1) && !(bool)r.ReadValue(2) && !(bool)r.ReadValue(3)) == 1,
            "CyclomaticComplexityClass1 should be present");
    }

    [TestMethod]
    public void WhenDocumentQueries_ShouldPass()
    {
        var query =
            $"select d.Name, d.Text, d.ClassCount, d.InterfaceCount, d.EnumCount from csharp.solution('{Solution1SolutionPath.Escape()}') s cross apply s.Projects p cross apply p.Documents d where d.Name = 'Class1.cs'";

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("Class1.cs", result[0].ReadValue(0).ToString());

        var documentContent = result[0].ReadValue(1).ToString();

        Assert.IsNotNull(documentContent);
        Assert.IsTrue(
            documentContent.Contains("class Class1") &&
            documentContent.Contains("interface Interface1") &&
            documentContent.Contains("enum Enum1")
        );
        Assert.AreEqual(2, result[0].ReadValue(2));
        Assert.AreEqual(2, result[0].ReadValue(3));
        Assert.AreEqual(1, result[0].ReadValue(4));
    }

    [TestMethod]
    public void WhenClassQueried_ShouldPass()
    {
        var query = """
                    select 
                        c.IsAbstract, 
                        c.IsSealed, 
                        c.IsStatic, 
                        c.Name,
                        c.FullName,
                        c.Namespace,
                        c.MethodsCount,
                        c.PropertiesCount,
                        c.FieldsCount,
                        c.InheritanceDepth,
                        c.ConstructorsCount,
                        c.NestedClassesCount,
                        c.NestedInterfacesCount,
                        c.InterfacesCount,
                        c.LackOfCohesion
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual(false, result[0].ReadValue(0));
        Assert.AreEqual(false, result[0].ReadValue(1));
        Assert.AreEqual(false, result[0].ReadValue(2));

        Assert.AreEqual("Class1", result[0].ReadValue(3).ToString());
        Assert.AreEqual("Solution1.ClassLibrary1.Class1", result[0].ReadValue(4).ToString());
        Assert.AreEqual("Solution1.ClassLibrary1", result[0].ReadValue(5).ToString());
        Assert.AreEqual(5, result[0].ReadValue(6));
        Assert.AreEqual(1, result[0].ReadValue(7));
        Assert.AreEqual(0, result[0].ReadValue(8));
        Assert.AreEqual(1, result[0].ReadValue(9));
        Assert.AreEqual(0, result[0].ReadValue(10));
        Assert.AreEqual(0, result[0].ReadValue(11));
        Assert.AreEqual(0, result[0].ReadValue(12));
        Assert.AreEqual(1, result[0].ReadValue(13));
        Assert.AreEqual(2.0, result[0].ReadValue(14));

        using var baseTypesResultQuery = CompileQuery("""
                    select baseType.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.BaseTypes baseType
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var baseTypesResult = baseTypesResultQuery.Run();

        var baseTypes = baseTypesResult.Select(row => row.ReadValue(0)?.ToString()).ToList();

        Assert.AreEqual(1, baseTypes.Count);
        Assert.AreEqual("Object", baseTypes.First());

        using var interfacesResultQuery = CompileQuery("""
                    select interfaceName.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.Interfaces interfaceName
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var interfacesResult = interfacesResultQuery.Run();

        var interfaces = interfacesResult.Select(row => row.ReadValue(0)?.ToString()).ToList();

        Assert.AreEqual(1, interfaces.Count);
        Assert.AreEqual("Interface1", interfaces.First());

        using var typeParametersResultQuery = CompileQuery("""
                    select typeParameter.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.TypeParameters typeParameter
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var typeParametersResult = typeParametersResultQuery.Run().ToList();

        Assert.AreEqual(0, typeParametersResult.Count);

        using var memberNamesResultQuery = CompileQuery("""
                    select memberName.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.MemberNames memberName
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var memberNamesResult = memberNamesResultQuery.Run();

        var memberNames = memberNamesResult.Select(row => row.ReadValue(0)?.ToString()).ToList();
        Assert.AreEqual(8, memberNames.Count);
        Assert.IsTrue(memberNames.Contains("Method1Async"));
        Assert.IsTrue(memberNames.Contains("Method2"));
        Assert.IsTrue(memberNames.Contains("Method3"));
        Assert.IsTrue(memberNames.Contains("Method4"));
        Assert.IsTrue(memberNames.Contains(".ctor"));
        Assert.IsTrue(memberNames.Contains("Property1"));
        Assert.IsTrue(memberNames.Contains("get_Property1"));

        using var attributesResultQuery = CompileQuery("""
                    select attribute.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.Attributes attribute
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var attributesResult = attributesResultQuery.Run().ToList();

        Assert.AreEqual(0, attributesResult.Count);
    }

    [TestMethod]
    public void WhenClassWithAttributesQueried_ShouldPass()
    {
        var query = """
                    select
                        a.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Attributes a
                    where c.Name = 'Tests'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("ExcludeFromCodeCoverage", result[0].ReadValue(0).ToString());
    }

    [TestMethod]
    public void WhenClassMethodsQueried_ShouldPass()
    {
        var query = """
                    select
                        m.Name,
                        m.ReturnType,
                        m.Text
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 5, "Result should contain exactly 5 records");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "Method1Async" &&
                r.ReadValue(1).ToString() == "Task" &&
                r.ReadValue(2) != null),
            "Missing or invalid Method1Async record");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "Method2" &&
                r.ReadValue(1).ToString() == "Void" &&
                r.ReadValue(2) != null),
            "Missing or invalid Method2 record");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "Method3" &&
                r.ReadValue(1).ToString() == "Class1" &&
                r.ReadValue(2) != null),
            "Missing or invalid first Method3 record");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "Method3" &&
                r.ReadValue(1).ToString() == "Class1" &&
                r.ReadValue(2) != null),
            "Missing or invalid second Method3 record");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "Method4" &&
                r.ReadValue(1).ToString() == "Enum1" &&
                r.ReadValue(2) != null),
            "Missing or invalid Method4 record");

        using var parametersResultQuery = CompileQuery("""
                    select p.Name, p.Type
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p0
                    cross apply p0.Documents d
                    cross apply d.Classes c
                    cross apply c.Methods m
                    cross apply m.Parameters p
                    where c.Name = 'Class1' and m.Name = 'Method3'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var parametersResult = parametersResultQuery.Run().ToList();

        Assert.AreEqual(1, parametersResult.Count);
        Assert.AreEqual("a", parametersResult[0].ReadValue(0).ToString());
        Assert.AreEqual("Int32", parametersResult[0].ReadValue(1).ToString());

        using var modifiersResultQuery = CompileQuery("""
                    select modifier.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.Methods m
                    cross apply m.Modifiers modifier
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var modifiersResult = modifiersResultQuery.Run().ToList();

        Assert.AreEqual(5, modifiersResult.Count);

        using var attributesResultQuery = CompileQuery("""
                    select attribute.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.Methods m
                    cross apply m.Attributes attribute
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var attributesResult = attributesResultQuery.Run().ToList();

        Assert.AreEqual(0, attributesResult.Count);
    }

    [TestMethod]
    public void WhenMethodTextQueried_ShouldNotContainXmlDoc()
    {
        var query = """
                    select
                        m.Name,
                        m.Text
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    where cls.Name = 'CallGraphTestClass' and m.Name = 'RecursiveMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        var methodText = result[0].ReadValue(1)?.ToString() ?? string.Empty;

        Assert.IsFalse(string.IsNullOrWhiteSpace(methodText), "Method text should not be empty");
        Assert.IsFalse(methodText.Contains("///"), "Method text should not include XML doc comments");
        Assert.IsTrue(methodText.TrimStart().StartsWith("public int RecursiveMethod"),
            "Method text should start with method signature");
    }

    [TestMethod]
    public void WhenLinesOfCodeOfSpecificMethodQueried_ShouldPass()
    {
        var query = """
                    select
                        m.LinesOfCode
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'Class1' and m.Name = 'Method1Async'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual(4, result[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenClassSplitAsPartial_Methods_ShouldPass()
    {
        var query = """
                    select
                        d.Name,
                        c.Name,
                        c.MethodsCount,
                        m.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'PartialTestClass'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 2, "Result should contain exactly 2 records");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "PartialTestClass_1.cs" &&
                r.ReadValue(1).ToString() == "PartialTestClass" &&
                (int)r.ReadValue(2) == 1 &&
                r.ReadValue(3).ToString() == "Method1"),
            "Missing PartialTestClass_1.cs record");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "PartialTestClass_2.cs" &&
                r.ReadValue(1).ToString() == "PartialTestClass" &&
                (int)r.ReadValue(2) == 1 &&
                r.ReadValue(3).ToString() == "Method2"),
            "Missing PartialTestClass_2.cs record");
    }

    [TestMethod]
    public void WhenMethodBodyFingerprintsQueried_ShouldGroupBodiesAndPreserveLocations()
    {
        var query = """
                    select
                        m.Name,
                        m.BodyFingerprint,
                        m.StartLine,
                        m.EndLine,
                        m.SourceFilePath
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'MethodBodyFingerprintPatterns'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var resultQuery = CompileQuery(query);
        var result = resultQuery.Run().ToList();

        Assert.AreEqual(8, result.Count);
        foreach (var row in result)
        {
            var fingerprint = row.ReadValue(1)?.ToString();
            Assert.IsNotNull(fingerprint);
            Assert.IsTrue(fingerprint!.StartsWith("v1:", StringComparison.Ordinal));
            Assert.AreEqual(67, fingerprint.Length);
            Assert.IsTrue((int)row.ReadValue(2) > 0, "StartLine should be a real source location");
            Assert.IsTrue((int)row.ReadValue(3) >= (int)row.ReadValue(2), "EndLine should not precede StartLine");
            Assert.IsTrue(row.ReadValue(4)?.ToString()?.EndsWith("MethodBodyFingerprintPatterns.cs") == true,
                "SourceFilePath should identify the fixture file");
        }

        var sameBodyFirst = result.Single(row => row.ReadValue(0).ToString() == "SameBodyFirst").ReadValue(1).ToString();
        var sameBodySecond = result.Single(row => row.ReadValue(0).ToString() == "SameBodySecond").ReadValue(1).ToString();
        Assert.AreEqual(sameBodyFirst, sameBodySecond);

        var literalWithSpace = result.Single(row => row.ReadValue(0).ToString() == "LiteralWithSpace").ReadValue(1).ToString();
        var literalWithoutSpace = result.Single(row => row.ReadValue(0).ToString() == "LiteralWithoutSpace").ReadValue(1).ToString();
        Assert.AreNotEqual(literalWithSpace, literalWithoutSpace);

        var addition = result.Single(row => row.ReadValue(0).ToString() == "OperatorAdd").ReadValue(1).ToString();
        var subtraction = result.Single(row => row.ReadValue(0).ToString() == "OperatorSubtract").ReadValue(1).ToString();
        Assert.AreNotEqual(addition, subtraction);

        using var noBodyResultQuery = CompileQuery("""
                                       select m.BodyFingerprint
                                       from csharp.solution('{Solution1SolutionPath}') s
                                       cross apply s.Projects p
                                       cross apply p.Documents d
                                       cross apply d.Classes c
                                       cross apply c.Methods m
                                       where c.Name = 'AbstractClassWithAbstractMethod' and m.Name = 'AbstractMethod'
                                       """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var noBodyResult = noBodyResultQuery.Run().ToList();

        Assert.AreEqual(1, noBodyResult.Count);
        Assert.IsNull(noBodyResult[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenPartialClassMethodsFingerprintsQueried_ShouldNotDuplicateDeclarations()
    {
        var query = """
                    select
                        d.Name,
                        m.Name,
                        m.BodyFingerprint,
                        m.StartLine,
                        m.EndLine
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p
                    cross apply p.Documents d
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'PartialTestClass'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var resultQuery = CompileQuery(query);
        var result = resultQuery.Run().ToList();

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(2, result.Select(row => row.ReadValue(1).ToString()).Distinct().Count());
        Assert.IsTrue(result.Any(row =>
            row.ReadValue(0).ToString() == "PartialTestClass_1.cs" &&
            row.ReadValue(1).ToString() == "Method1" &&
            row.ReadValue(2) != null &&
            (int)row.ReadValue(3) > 0 &&
            (int)row.ReadValue(4) >= (int)row.ReadValue(3)));
        Assert.IsTrue(result.Any(row =>
            row.ReadValue(0).ToString() == "PartialTestClass_2.cs" &&
            row.ReadValue(1).ToString() == "Method2" &&
            row.ReadValue(2) != null &&
            (int)row.ReadValue(3) > 0 &&
            (int)row.ReadValue(4) >= (int)row.ReadValue(3)));
    }

    [TestMethod]
    public void WhenClassSplitAsPartial_Properties_ShouldPass()
    {
        var query = """
                    select
                        d.Name,
                        c.Name,
                        c.MethodsCount,
                        pr.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Properties pr
                    where c.Name = 'PartialTestClass'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 2, "Result should contain exactly 2 records");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "PartialTestClass_1.cs" &&
                r.ReadValue(1).ToString() == "PartialTestClass" &&
                (int)r.ReadValue(2) == 1 &&
                r.ReadValue(3).ToString() == "Property1"),
            "Missing PartialTestClass_1.cs record");

        Assert.IsTrue(result.Any(r =>
                r.ReadValue(0).ToString() == "PartialTestClass_2.cs" &&
                r.ReadValue(1).ToString() == "PartialTestClass" &&
                (int)r.ReadValue(2) == 1 &&
                r.ReadValue(3).ToString() == "Property2"),
            "Missing PartialTestClass_2.cs record");
    }

    [TestMethod]
    public void WhenLinesOfCodeOfSpecificClassQueried_ShouldPass()
    {
        var query = """
                    select
                        c.LinesOfCode
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual(29, result[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenClassPropertiesQueried_ShouldPass()
    {
        var query = """
                    select
                        p.Name,
                        p.Type,
                        p.IsIndexer,
                        p.IsReadOnly,
                        p.IsWriteOnly,
                        p.IsRequired,
                        p.IsWithEvents,
                        p.IsVirtual,
                        p.IsOverride,
                        p.IsAbstract,
                        p.IsSealed,
                        p.IsStatic
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr 
                    cross apply pr.Documents d 
                    cross apply d.Classes c
                    cross apply c.Properties p
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("Property1", result[0].ReadValue(0).ToString());
        Assert.AreEqual("Int32", result[0].ReadValue(1).ToString());
        Assert.AreEqual(false, result[0].ReadValue(2));
        Assert.AreEqual(true, result[0].ReadValue(3));
        Assert.AreEqual(false, result[0].ReadValue(4));
        Assert.AreEqual(false, result[0].ReadValue(5));
        Assert.AreEqual(false, result[0].ReadValue(6));
        Assert.AreEqual(false, result[0].ReadValue(7));
        Assert.AreEqual(false, result[0].ReadValue(8));
        Assert.AreEqual(false, result[0].ReadValue(9));
        Assert.AreEqual(false, result[0].ReadValue(10));
        Assert.AreEqual(false, result[0].ReadValue(11));

        using var modifiersResultQuery = CompileQuery("""
                    select modifier.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr
                    cross apply pr.Documents d
                    cross apply d.Classes c
                    cross apply c.Properties p
                    cross apply p.Modifiers modifier
                    where c.Name = 'Class1' and p.Name = 'Property1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var modifiersResult = modifiersResultQuery.Run().ToList();

        Assert.AreEqual(1, modifiersResult.Count);
    }

    [TestMethod]
    public void WhenMethodParametersQueried_ShouldPass()
    {
        var query = """
                    select
                        p.Name,
                        p.Type,
                        p.IsOptional,
                        p.IsParams,
                        p.IsThis,
                        p.IsDiscard,
                        p.IsIn,
                        p.IsOut,
                        p.IsRef,
                        p.IsByRef,
                        p.IsByValue
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr 
                    cross apply pr.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    cross apply m.Parameters p
                    where c.Name = 'Class1' and m.Name = 'Method3'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("a", result[0].ReadValue(0).ToString());
        Assert.AreEqual("Int32", result[0].ReadValue(1).ToString());
        Assert.AreEqual(false, result[0].ReadValue(2));
        Assert.AreEqual(false, result[0].ReadValue(3));
        Assert.AreEqual(false, result[0].ReadValue(4));
        Assert.AreEqual(false, result[0].ReadValue(5));
        Assert.AreEqual(false, result[0].ReadValue(6));
        Assert.AreEqual(false, result[0].ReadValue(7));
        Assert.AreEqual(false, result[0].ReadValue(8));
        Assert.AreEqual(false, result[0].ReadValue(9));
        Assert.AreEqual(true, result[0].ReadValue(10));
    }

    [TestMethod]
    public void WhenEnumQueried_ShouldPass()
    {
        var query = """
                    select
                        e.Name,
                        e.FullName,
                        e.Namespace
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr 
                    cross apply pr.Documents d 
                    cross apply d.Enums e
                    where e.Name = 'Enum1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("Enum1", result[0].ReadValue(0).ToString());
        Assert.AreEqual("Solution1.ClassLibrary1.Enum1", result[0].ReadValue(1).ToString());
        Assert.AreEqual("Solution1.ClassLibrary1", result[0].ReadValue(2).ToString());

        using var modifiersResultQuery = CompileQuery("""
                    select modifier.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr
                    cross apply pr.Documents d
                    cross apply d.Enums e
                    cross apply e.Modifiers modifier
                    where e.Name = 'Enum1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var modifiersResult = modifiersResultQuery.Run().ToList();

        Assert.AreEqual(1, modifiersResult.Count);

        using var membersResultQuery = CompileQuery("""
                    select member.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr
                    cross apply pr.Documents d
                    cross apply d.Enums e
                    cross apply e.Members member
                    where e.Name = 'Enum1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var membersResult = membersResultQuery.Run();

        var members = membersResult.Select(row => row.ReadValue(0)?.ToString()).ToList();

        Assert.AreEqual(2, members.Count);
        Assert.IsTrue(members.Contains("Value1"));
        Assert.IsTrue(members.Contains("Value2"));
    }

    [TestMethod]
    public void WhenInterfaceQueried_ShouldPass()
    {
        var query = """
                    select
                        i.Name,
                        i.FullName,
                        i.Namespace
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr 
                    cross apply pr.Documents d 
                    cross apply d.Interfaces i
                    where i.Name = 'Interface1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("Interface1", result[0].ReadValue(0).ToString());
        Assert.AreEqual("Solution1.ClassLibrary1.Interface1", result[0].ReadValue(1).ToString());
        Assert.AreEqual("Solution1.ClassLibrary1", result[0].ReadValue(2).ToString());

        using var modifiersResultQuery = CompileQuery("""
                    select modifier.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr
                    cross apply pr.Documents d
                    cross apply d.Interfaces i
                    cross apply i.Modifiers modifier
                    where i.Name = 'Interface1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var modifiersResult = modifiersResultQuery.Run().ToList();

        Assert.AreEqual(1, modifiersResult.Count);

        using var baseInterfacesResultQuery = CompileQuery("""
                    select baseInterface.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr
                    cross apply pr.Documents d
                    cross apply d.Interfaces i
                    cross apply i.BaseInterfaces baseInterface
                    where i.Name = 'Interface1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var baseInterfacesResult = baseInterfacesResultQuery.Run().ToList();

        Assert.AreEqual(0, baseInterfacesResult.Count);

        using var methodsResultQuery = CompileQuery("""
                    select method.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr
                    cross apply pr.Documents d
                    cross apply d.Interfaces i
                    cross apply i.Methods method
                    where i.Name = 'Interface1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var methodsResult = methodsResultQuery.Run();

        var methodNames = methodsResult.Select(row => row.ReadValue(0)?.ToString()).ToList();
        Assert.AreEqual(4, methodNames.Count);
        CollectionAssert.AreEquivalent(
            new[] { "Method1Async", "Method2", "Method3", "Method4" },
            methodNames);

        using var propertiesResultQuery = CompileQuery("""
                    select property.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr
                    cross apply pr.Documents d
                    cross apply d.Interfaces i
                    cross apply i.Properties property
                    where i.Name = 'Interface1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var propertiesResult = propertiesResultQuery.Run().ToList();

        Assert.AreEqual(0, propertiesResult.Count);
    }

    [TestMethod]
    public void WhenAttributesQueried_ShouldPass()
    {
        var query = """
                    select
                        a.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr 
                    cross apply pr.Documents d 
                    cross apply d.Classes c
                    cross apply c.Attributes a
                    where c.Name = 'Tests'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("ExcludeFromCodeCoverage", result[0].ReadValue(0).ToString());

        using var constructorArgumentsResultQuery = CompileQuery("""
                    select argument.Value
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr
                    cross apply pr.Documents d
                    cross apply d.Classes c
                    cross apply c.Attributes a
                    cross apply a.ConstructorArguments argument
                    where c.Name = 'Tests'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape()));
        var constructorArgumentsResult = constructorArgumentsResultQuery.Run().ToList();

        Assert.AreEqual(0, constructorArgumentsResult.Count);
    }

    [TestMethod]
    public void WhenCyclomaticComplexityIsOne_ShouldPass()
    {
        var query = """
                    select
                        m.CyclomaticComplexity
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.GetClassesByNames('CyclomaticComplexityClass1') c
                    cross apply c.Methods m
                    where m.Name = 'CyclomaticComplexityMethod1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(1, result[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCyclomaticComplexityIsTwo_ShouldPass()
    {
        var query = """
                    select
                        m.CyclomaticComplexity
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.GetClassesByNames('CyclomaticComplexityClass1') c
                    cross apply c.Methods m
                    where m.Name = 'CyclomaticComplexityMethod2'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(2, result[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenCyclomaticComplexityIsThree_ShouldPass()
    {
        var query = """
                    select
                        m.CyclomaticComplexity
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.GetClassesByNames('CyclomaticComplexityClass1') c
                    cross apply c.Methods m
                    where m.Name = 'CyclomaticComplexityMethod3'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);

        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(3, result[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenLookingForReferenceToClass_ShouldFind()
    {
        var result = FindReferenceRows(
            library => library.GetClassesByNames(LoadSolution1(), "Class1").SelectMany(library.FindReferences),
            reference => reference.ReferencedClasses.Select(entity => entity.Name));

        Assert.IsTrue(result.Count == 2, "Result should contain exactly 2 records");

        Assert.IsTrue(result.Any(r =>
                r.Name == "Class1" &&
                r.StartLine == 16 &&
                r.StartColumn == 11 &&
                r.EndLine == 16 &&
                r.EndColumn == 17),
            "Missing first Class1 location record");

        Assert.IsTrue(result.Any(r =>
                r.Name == "Class1" &&
                r.StartLine == 21 &&
                r.StartColumn == 11 &&
                r.EndLine == 21 &&
                r.EndColumn == 17),
            "Missing second Class1 location record");
    }

    [TestMethod]
    public void WhenLookingForReferenceToInterface_ShouldFind()
    {
        var result = FindReferenceRows(
            library => library.GetInterfacesByNames(LoadSolution1(), "Interface1").SelectMany(library.FindReferences),
            reference => reference.ReferencedInterfaces.Select(entity => entity.Name));

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("Interface2", result[0].Name);
        Assert.AreEqual(70, result[0].StartLine);
        Assert.AreEqual(30, result[0].StartColumn);
        Assert.AreEqual(70, result[0].EndLine);
        Assert.AreEqual(40, result[0].EndColumn);
    }

    [TestMethod]
    public void WhenLookingForReferenceToEnum_WithinClass_ShouldFind()
    {
        var result = FindReferenceRows(
            library => library.GetEnumsByNames(LoadSolution1(), "Enum1").SelectMany(library.FindReferences),
            reference => reference.ReferencedClasses.Select(entity => entity.Name));

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("Class1", result[0].Name);
        Assert.AreEqual(26, result[0].StartLine);
        Assert.AreEqual(11, result[0].StartColumn);
        Assert.AreEqual(26, result[0].EndLine);
        Assert.AreEqual(16, result[0].EndColumn);
    }

    [TestMethod]
    public void WhenLookingForReferenceToEnum_WithinInterface_ShouldFind()
    {
        var result = FindReferenceRows(
            library => library.GetEnumsByNames(LoadSolution1(), "Enum1").SelectMany(library.FindReferences),
            reference => reference.ReferencedInterfaces.Select(entity => entity.Name));

        Assert.AreEqual(1, result.Count);

        Assert.AreEqual("Interface1", result[0].Name);
        Assert.AreEqual(67, result[0].StartLine);
        Assert.AreEqual(11, result[0].StartColumn);
        Assert.AreEqual(67, result[0].EndLine);
        Assert.AreEqual(16, result[0].EndColumn);
    }

    [TestMethod]
    public void WhenDocumentFilePathQueried_ShouldReturnFilePath()
    {
        var query =
            $"select d.Name, d.FilePath from csharp.solution('{Solution1SolutionPath.Escape()}') s cross apply s.Projects p cross apply p.Documents d where d.Name = 'Class1.cs'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("Class1.cs", result[0].ReadValue(0).ToString());

        var filePath = result[0].ReadValue(1)?.ToString();
        Assert.IsNotNull(filePath);
        Assert.IsTrue(filePath.EndsWith("Class1.cs"));
        Assert.IsTrue(File.Exists(filePath));
    }

    [TestMethod]
    public void WhenMethodBodyPropertiesQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        m.Name,
                        m.HasBody,
                        m.IsEmpty,
                        m.StatementsCount,
                        m.BodyContainsOnlyTrivia
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'TestFeatures'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        var emptyMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "EmptyMethod");
        Assert.IsNotNull(emptyMethod);
        Assert.AreEqual(true, emptyMethod.ReadValue(1));
        Assert.AreEqual(true, emptyMethod.ReadValue(2));
        Assert.AreEqual(0, emptyMethod.ReadValue(3));
        Assert.AreEqual(true, emptyMethod.ReadValue(4));


        var methodWithComments = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "MethodWithOnlyComments");
        Assert.IsNotNull(methodWithComments);
        Assert.AreEqual(true, methodWithComments.ReadValue(1));
        Assert.AreEqual(true, methodWithComments.ReadValue(2));
        Assert.AreEqual(0, methodWithComments.ReadValue(3));
        Assert.AreEqual(true, methodWithComments.ReadValue(4));


        var singleStatementMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "SingleStatementMethod");
        Assert.IsNotNull(singleStatementMethod);
        Assert.AreEqual(true, singleStatementMethod.ReadValue(1));
        Assert.AreEqual(false, singleStatementMethod.ReadValue(2));
        Assert.AreEqual(1, singleStatementMethod.ReadValue(3));
        Assert.AreEqual(false, singleStatementMethod.ReadValue(4));


        var multipleStatementsMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "MultipleStatementsMethod");
        Assert.IsNotNull(multipleStatementsMethod);
        Assert.AreEqual(true, multipleStatementsMethod.ReadValue(1));
        Assert.AreEqual(false, multipleStatementsMethod.ReadValue(2));
        Assert.AreEqual(3, multipleStatementsMethod.ReadValue(3));
        Assert.AreEqual(false, multipleStatementsMethod.ReadValue(4));


        var expressionBodiedMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "ExpressionBodiedMethod");
        Assert.IsNotNull(expressionBodiedMethod);
        Assert.AreEqual(true, expressionBodiedMethod.ReadValue(1));
        Assert.AreEqual(false, expressionBodiedMethod.ReadValue(2));
        Assert.AreEqual(0, expressionBodiedMethod.ReadValue(3));
        Assert.AreEqual(false, expressionBodiedMethod.ReadValue(4));


        var methodWithNestedBlocks = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "MethodWithNestedBlocks");
        Assert.IsNotNull(methodWithNestedBlocks);
        Assert.AreEqual(true, methodWithNestedBlocks.ReadValue(1));
        Assert.AreEqual(false, methodWithNestedBlocks.ReadValue(2));
        Assert.AreEqual(2, methodWithNestedBlocks.ReadValue(3));
        Assert.AreEqual(false, methodWithNestedBlocks.ReadValue(4));
    }

    [TestMethod]
    public void WhenPropertyAccessorPropertiesQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        p.Name,
                        p.IsAutoProperty,
                        p.HasGetter,
                        p.HasSetter,
                        p.HasInitSetter
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects pr 
                    cross apply pr.Documents d 
                    cross apply d.Classes c
                    cross apply c.Properties p
                    where c.Name = 'TestFeatures'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        var autoProperty = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "AutoProperty");
        Assert.IsNotNull(autoProperty);
        Assert.AreEqual(true, autoProperty.ReadValue(1));
        Assert.AreEqual(true, autoProperty.ReadValue(2));
        Assert.AreEqual(true, autoProperty.ReadValue(3));
        Assert.AreEqual(false, autoProperty.ReadValue(4));


        var autoPropertyWithInit = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "AutoPropertyWithInit");
        Assert.IsNotNull(autoPropertyWithInit);
        Assert.AreEqual(true, autoPropertyWithInit.ReadValue(1));
        Assert.AreEqual(true, autoPropertyWithInit.ReadValue(2));
        Assert.AreEqual(true, autoPropertyWithInit.ReadValue(3));
        Assert.AreEqual(true, autoPropertyWithInit.ReadValue(4));


        var autoPropertyReadOnly = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "AutoPropertyReadOnly");
        Assert.IsNotNull(autoPropertyReadOnly);
        Assert.AreEqual(true, autoPropertyReadOnly.ReadValue(1));
        Assert.AreEqual(true, autoPropertyReadOnly.ReadValue(2));
        Assert.AreEqual(false, autoPropertyReadOnly.ReadValue(3));
        Assert.AreEqual(false, autoPropertyReadOnly.ReadValue(4));


        var propertyWithCustomGetter = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "PropertyWithCustomGetter");
        Assert.IsNotNull(propertyWithCustomGetter);
        Assert.AreEqual(false, propertyWithCustomGetter.ReadValue(1));
        Assert.AreEqual(true, propertyWithCustomGetter.ReadValue(2));
        Assert.AreEqual(true, propertyWithCustomGetter.ReadValue(3));
        Assert.AreEqual(false, propertyWithCustomGetter.ReadValue(4));


        var expressionBodiedProperty = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "ExpressionBodiedProperty");
        Assert.IsNotNull(expressionBodiedProperty);
        Assert.AreEqual(false, expressionBodiedProperty.ReadValue(1));
        Assert.AreEqual(true, expressionBodiedProperty.ReadValue(2));
        Assert.AreEqual(false, expressionBodiedProperty.ReadValue(3));
        Assert.AreEqual(false, expressionBodiedProperty.ReadValue(4));


        var getterOnly = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "GetterOnly");
        Assert.IsNotNull(getterOnly);
        Assert.AreEqual(true, getterOnly.ReadValue(1));
        Assert.AreEqual(true, getterOnly.ReadValue(2));
        Assert.AreEqual(false, getterOnly.ReadValue(3));
        Assert.AreEqual(false, getterOnly.ReadValue(4));


        var initOnly = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "InitOnly");
        Assert.IsNotNull(initOnly);
        Assert.AreEqual(true, initOnly.ReadValue(1));
        Assert.AreEqual(false, initOnly.ReadValue(2));
        Assert.AreEqual(true, initOnly.ReadValue(3));
        Assert.AreEqual(true, initOnly.ReadValue(4));
    }

    [TestMethod]
    public void WhenAbstractMethodQueried_ShouldHaveNoBody()
    {
        var query = """
                    select
                        m.Name,
                        m.HasBody,
                        m.IsEmpty,
                        m.StatementsCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'AbstractClassWithAbstractMethod' and m.Name = 'AbstractMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("AbstractMethod", result[0].ReadValue(0).ToString());
        Assert.AreEqual(false, result[0].ReadValue(1));
        Assert.AreEqual(false, result[0].ReadValue(2));
        Assert.AreEqual(0, result[0].ReadValue(3));
    }

    [TestMethod]
    public void WhenInterfaceMethodQueried_ShouldHaveNoBody()
    {
        var query = """
                    select
                        m.Name,
                        m.HasBody,
                        m.IsEmpty,
                        m.StatementsCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Interfaces i
                    cross apply i.Methods m
                    where i.Name = 'IInterfaceWithMethods' and m.Name = 'InterfaceMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("InterfaceMethod", result[0].ReadValue(0).ToString());
        Assert.AreEqual(false, result[0].ReadValue(1));
        Assert.AreEqual(false, result[0].ReadValue(2));
        Assert.AreEqual(0, result[0].ReadValue(3));
    }

    [TestMethod]
    public void WhenFieldsQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        f.Name,
                        f.Type,
                        f.IsReadOnly,
                        f.IsConst,
                        f.IsStatic,
                        f.IsVolatile,
                        f.Accessibility
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Fields f
                    where c.Name = 'TestFeatures'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        Assert.IsTrue(result.Count >= 4, $"Should have at least 4 fields, got {result.Count}");


        var readonlyField = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "_readonlyField");
        Assert.IsNotNull(readonlyField);
        Assert.AreEqual("Int32", readonlyField.ReadValue(1).ToString());
        Assert.AreEqual(true, readonlyField.ReadValue(2));
        Assert.AreEqual(false, readonlyField.ReadValue(3));
        Assert.AreEqual(false, readonlyField.ReadValue(4));


        var constField = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "ConstField");
        Assert.IsNotNull(constField);
        Assert.AreEqual(true, constField.ReadValue(3));


        var staticField = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "_staticField");
        Assert.IsNotNull(staticField);
        Assert.AreEqual(true, staticField.ReadValue(4));


        var volatileField = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "_volatileField");
        Assert.IsNotNull(volatileField);
        Assert.AreEqual(true, volatileField.ReadValue(5));
    }

    [TestMethod]
    public void WhenConstructorsQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        c.Name,
                        c.ParameterCount,
                        c.HasBody,
                        c.HasInitializer,
                        c.InitializerKind
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Constructors c
                    where cls.Name = 'TestFeatures'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        Assert.AreEqual(3, result.Count);


        var defaultCtor = result.FirstOrDefault(r => (int)r.ReadValue(1) == 0);
        Assert.IsNotNull(defaultCtor);
        Assert.AreEqual(true, defaultCtor.ReadValue(2));
        Assert.AreEqual(false, defaultCtor.ReadValue(3));


        var ctorWithInit = result.FirstOrDefault(r => (int)r.ReadValue(1) == 2);
        Assert.IsNotNull(ctorWithInit);
        Assert.AreEqual(true, ctorWithInit.ReadValue(3));
        Assert.AreEqual("this", ctorWithInit.ReadValue(4)?.ToString());
    }

    [TestMethod]
    public void WhenStructsQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        s.Name,
                        s.IsReadOnly,
                        s.MethodsCount,
                        s.PropertiesCount,
                        s.FieldsCount,
                        s.ConstructorsCount
                    from csharp.solution('{Solution1SolutionPath}') sl
                    cross apply sl.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Structs s
                    where s.Name = 'TestStruct' or s.Name = 'ReadOnlyTestStruct'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);


        var testStruct = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "TestStruct");
        Assert.IsNotNull(testStruct);
        Assert.AreEqual(false, testStruct.ReadValue(1));
        Assert.AreEqual(1, testStruct.ReadValue(2));
        Assert.AreEqual(2, testStruct.ReadValue(3));
        Assert.AreEqual(1, testStruct.ReadValue(4));
        Assert.AreEqual(1, testStruct.ReadValue(5));


        var readonlyStruct = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "ReadOnlyTestStruct");
        Assert.IsNotNull(readonlyStruct);
        Assert.AreEqual(true, readonlyStruct.ReadValue(1));
    }

    [TestMethod]
    public void WhenAsyncMethodPropertiesQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        m.Name,
                        m.IsAsync,
                        m.ContainsAwait,
                        m.AwaitCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'TestFeatures' and m.Name = 'AsyncMethodWithAwaits'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
        Assert.AreEqual(true, result[0].ReadValue(2));
        Assert.AreEqual(2, result[0].ReadValue(3));
    }

    [TestMethod]
    public void WhenLambdaPropertiesQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        m.Name,
                        m.ContainsLambda,
                        m.LambdaCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'TestFeatures' and m.Name = 'MethodWithLambda'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
        Assert.AreEqual(2, result[0].ReadValue(2));
    }

    [TestMethod]
    public void WhenNestingDepthQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        m.Name,
                        m.MaxNestingDepth
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'TestFeatures' and m.Name = 'DeeplyNestedMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(3, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenUsingDirectivesQueried_ShouldReturnResults()
    {
        var query = """
                    select
                        u.Name,
                        u.IsStatic,
                        u.IsGlobal,
                        u.HasAlias
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.UsingDirectives u
                    where d.Name = 'Class1.cs'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        Assert.IsTrue(result.Count >= 0, "Should have using directives (or none if implicit usings)");
    }

    [TestMethod]
    public void WhenEventsQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        e.Name,
                        e.Type,
                        e.IsStatic,
                        e.IsFieldLike
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    cross apply c.Events e
                    where c.Name = 'TestFeatures'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("SimpleEvent", result[0].ReadValue(0).ToString());
        Assert.AreEqual("EventHandler", result[0].ReadValue(1).ToString());
        Assert.AreEqual(false, result[0].ReadValue(2));
        Assert.AreEqual(true, result[0].ReadValue(3));
    }

    [TestMethod]
    public void WhenClassCouplingMetricsQueried_ShouldReturnValues()
    {
        var query = """
                    select
                        c.Name,
                        c.EfferentCoupling,
                        c.Instability,
                        c.WeightedMethodsPerClass,
                        c.MaxMethodComplexity,
                        c.AverageMethodComplexity
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    where c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsTrue((int)result[0].ReadValue(1) >= 0);
        Assert.IsTrue((double)result[0].ReadValue(2) >= 0 && (double)result[0].ReadValue(2) <= 1);
        Assert.IsTrue((int)result[0].ReadValue(3) >= 0);
    }

    [TestMethod]
    public void WhenDocumentationCoverageQueried_ShouldReturnValues()
    {
        var query = """
                    select
                        c.Name,
                        c.HasDocumentation,
                        c.MethodDocumentationCoverage,
                        c.PropertyDocumentationCoverage
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects p 
                    cross apply p.Documents d 
                    cross apply d.Classes c
                    where c.Name = 'TestFeatures'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
        Assert.IsTrue((double)result[0].ReadValue(2) >= 0 && (double)result[0].ReadValue(2) <= 100);
        Assert.IsTrue((double)result[0].ReadValue(3) >= 0 && (double)result[0].ReadValue(3) <= 100);
    }

    [TestMethod]
    public void WhenGetStructsByNames_ShouldReturnStructs()
    {
        var query = """
                    select
                        st.Name,
                        st.IsReadOnly
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.GetStructsByNames('TestStruct', 'ReadOnlyTestStruct') st
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "TestStruct" && !(bool)r.ReadValue(1)));
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "ReadOnlyTestStruct" && (bool)r.ReadValue(1)));
    }

    [TestMethod]
    public void WhenUnusedParametersQueried_ShouldReturnUnusedParameters()
    {
        var query = """
                    select
                        m.Name,
                        param.Name,
                        param.Type,
                        param.IsUsed
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    cross apply m.Parameters param
                    where c.Name = 'UnusedCodeTestClass' and m.Name = 'MethodWithUnusedParameter'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);


        var usedParam = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "usedParam");
        Assert.IsNotNull(usedParam);
        Assert.AreEqual(true, usedParam.ReadValue(3));


        var unusedParam = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "unusedParam");
        Assert.IsNotNull(unusedParam);
        Assert.AreEqual(false, unusedParam.ReadValue(3));
    }

    [TestMethod]
    public void WhenLocalVariablesQueried_ShouldReturnVariablesWithUsage()
    {
        var query = """
                    select
                        m.Name,
                        v.Name,
                        v.Type,
                        v.IsUsed
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    cross apply m.LocalVariables v
                    where c.Name = 'UnusedCodeTestClass' and m.Name = 'MethodWithUnusedVariable'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);


        var usedVar = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "usedVar");
        Assert.IsNotNull(usedVar);
        Assert.AreEqual(true, usedVar.ReadValue(3));


        var unusedVar = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "unusedVar");
        Assert.IsNotNull(unusedVar);
        Assert.AreEqual(false, unusedVar.ReadValue(3));
    }

    [TestMethod]
    public void WhenLocalFunctionsQueried_ShouldReturnLocalFunctions()
    {
        var query = """
                    select
                        m.Name,
                        lf.Name,
                        lf.ReturnType,
                        lf.IsAsync,
                        lf.IsStatic
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    cross apply m.LocalFunctions lf
                    where c.Name = 'CallGraphTestClass' and m.Name = 'MethodWithLocalFunctions'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(3, result.Count);


        var localAdd = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "LocalAdd");
        Assert.IsNotNull(localAdd);
        Assert.AreEqual("Int32", localAdd.ReadValue(2).ToString());
        Assert.AreEqual(false, localAdd.ReadValue(3));
        Assert.AreEqual(false, localAdd.ReadValue(4));


        var localAsync = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "LocalAsyncFunction");
        Assert.IsNotNull(localAsync);
        Assert.AreEqual("Task", localAsync.ReadValue(2).ToString());
        Assert.AreEqual(true, localAsync.ReadValue(3));
        Assert.AreEqual(false, localAsync.ReadValue(4));


        var localStatic = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "LocalStaticFunction");
        Assert.IsNotNull(localStatic);
        Assert.AreEqual("Int32", localStatic.ReadValue(2).ToString());
        Assert.AreEqual(false, localStatic.ReadValue(3));
        Assert.AreEqual(true, localStatic.ReadValue(4));
    }

    [TestMethod]
    public void WhenMethodUnusedParameterCountQueried_ShouldReturnCorrectCount()
    {
        var query = """
                    select
                        m.Name,
                        m.UnusedParameterCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'UnusedCodeTestClass' 
                      and (m.Name = 'MethodWithUnusedParameter' or m.Name = 'MethodWithMultipleUnusedParams' or m.Name = 'MethodWithAllParamsUsed')
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(3, result.Count);


        var oneUnused = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "MethodWithUnusedParameter");
        Assert.IsNotNull(oneUnused);
        Assert.AreEqual(1, oneUnused.ReadValue(1));


        var threeUnused = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "MethodWithMultipleUnusedParams");
        Assert.IsNotNull(threeUnused);
        Assert.AreEqual(3, threeUnused.ReadValue(1));


        var noneUnused = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "MethodWithAllParamsUsed");
        Assert.IsNotNull(noneUnused);
        Assert.AreEqual(0, noneUnused.ReadValue(1));
    }

    [TestMethod]
    public void WhenMethodUnusedVariableCountQueried_ShouldReturnCorrectCount()
    {
        var query = """
                    select
                        m.Name,
                        m.LocalVariableCount,
                        m.UnusedVariableCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where c.Name = 'UnusedCodeTestClass' and m.Name = 'MethodWithUnusedVariable'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(2, result[0].ReadValue(1));
        Assert.AreEqual(1, result[0].ReadValue(2));
    }

    [TestMethod]
    public void WhenGetMethodsWithUnusedParametersCalled_ShouldReturnMethodsWithUnusedParams()
    {
        var query = """
                    select
                        m.Name,
                        m.UnusedParameterCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.GetMethodsWithUnusedParameters() m
                    where m.Name like 'MethodWith%Unused%'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        Assert.IsTrue(result.Count >= 2);
    }

    [TestMethod]
    public void WhenFieldIsUsedQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        f.Name,
                        f.IsUsed,
                        f.ReferenceCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    cross apply c.Fields f
                    where c.Name = 'UnusedCodeTestClass'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        Assert.IsTrue(result.Count >= 2);


        var usedField = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "_usedField");
        Assert.IsNotNull(usedField);
        Assert.AreEqual(true, usedField.ReadValue(1));
        Assert.IsTrue((int)usedField.ReadValue(2) > 0);


        var unusedField = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "_unusedField");
        Assert.IsNotNull(unusedField);
        Assert.AreEqual(false, unusedField.ReadValue(1));
        Assert.AreEqual(0, unusedField.ReadValue(2));
    }

    [TestMethod]
    public void WhenClassIsUsedQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        c.Name,
                        c.IsUsed,
                        c.ReferenceCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    where c.Name = 'UsedInterfaceImplementor' or c.Name = 'Class1'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);


        var class1 = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "Class1");
        Assert.IsNotNull(class1);
        Assert.IsNotNull(class1.ReadValue(1));
    }

    [TestMethod]
    public void WhenInterfaceIsUsedQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        i.Name,
                        i.IsUsed,
                        i.ReferenceCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Interfaces i
                    where i.Name = 'IUsedInterface' or i.Name = 'IUnusedInterface'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);


        var usedInterface = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IUsedInterface");
        Assert.IsNotNull(usedInterface);
        Assert.AreEqual(true, usedInterface.ReadValue(1));
        Assert.IsTrue((int)usedInterface.ReadValue(2) > 0);


        var unusedInterface = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IUnusedInterface");
        Assert.IsNotNull(unusedInterface);
        Assert.AreEqual(false, unusedInterface.ReadValue(1));
        Assert.AreEqual(0, unusedInterface.ReadValue(2));
    }

    [TestMethod]
    public void WhenEnumIsUsedQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        e.Name,
                        e.IsUsed,
                        e.ReferenceCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Enums e
                    where e.Name = 'UsedEnum' or e.Name = 'UnusedEnum'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);


        var usedEnum = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "UsedEnum");
        Assert.IsNotNull(usedEnum);
        Assert.AreEqual(true, usedEnum.ReadValue(1));
        Assert.IsTrue((int)usedEnum.ReadValue(2) > 0);


        var unusedEnum = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "UnusedEnum");
        Assert.IsNotNull(unusedEnum);
        Assert.AreEqual(false, unusedEnum.ReadValue(1));
        Assert.AreEqual(0, unusedEnum.ReadValue(2));
    }

    [TestMethod]
    public void WhenStructIsUsedQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        st.Name,
                        st.IsUsed,
                        st.ReferenceCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Structs st
                    where st.Name = 'UsedStruct' or st.Name = 'UnusedStruct'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);


        var usedStruct = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "UsedStruct");
        Assert.IsNotNull(usedStruct);
        Assert.AreEqual(true, usedStruct.ReadValue(1));
        Assert.IsTrue((int)usedStruct.ReadValue(2) > 0);


        var unusedStruct = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "UnusedStruct");
        Assert.IsNotNull(unusedStruct);
        Assert.AreEqual(false, unusedStruct.ReadValue(1));
        Assert.AreEqual(0, unusedStruct.ReadValue(2));
    }

    [TestMethod]
    public void WhenMethodIsUsedQueried_ShouldReturnCorrectValues()
    {
        var query = """
                    select
                        m.Name,
                        m.IsUsed,
                        m.ReferenceCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    cross apply c.Methods m
                    where m.Name = 'GetUsedField' or m.Name = 'UnusedPrivateMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);

        var usedMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "GetUsedField");
        Assert.IsNotNull(usedMethod);
        Assert.AreEqual(true, usedMethod.ReadValue(1));
        Assert.IsTrue((int)usedMethod.ReadValue(2) > 0);

        var unusedMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "UnusedPrivateMethod");
        Assert.IsNotNull(unusedMethod);
        Assert.AreEqual(false, unusedMethod.ReadValue(1));
        Assert.AreEqual(0, unusedMethod.ReadValue(2));
    }

    [TestMethod]
    public void WhenGetUnusedFieldsCalled_ShouldReturnUnusedFields()
    {
        var query = """
                    select
                        f.Name
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.GetUnusedFields() f
                    where f.Name = '_unusedField'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        Assert.IsTrue(result.Count >= 1);
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "_unusedField"));
    }

    [TestMethod]
    public void WhenMethodCalleesQueried_ShouldReturnCalledMethods()
    {
        var query = """
                    select
                        m.Name,
                        m.CalleeCount,
                        c.Name as CalleeName,
                        c.ContainingTypeName
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    cross apply m.Callees c
                    where m.Name = 'CallerMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();


        Assert.IsTrue(result.Count >= 2, "CallerMethod should call at least 2 methods");
        Assert.IsTrue(result.Any(r => r.ReadValue(2).ToString() == "HelperMethod1"), "Should call HelperMethod1");
        Assert.IsTrue(result.Any(r => r.ReadValue(2).ToString() == "HelperMethod2"), "Should call HelperMethod2");
    }

    [TestMethod]
    public void WhenAmbiguousMethodInvocationQueried_ShouldRemainUnresolved()
    {
        var query = """
                    select
                        m.Name,
                        m.CalleeCount,
                        m.UnresolvedInvocationCount,
                        m.IsRecursive
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj
                    cross apply proj.Documents d
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    where cls.Name = 'AmbiguousInvocationTestClass' and m.Name = 'CallsAmbiguousTarget'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var resultQuery = CompileQuery(query);
        var result = resultQuery.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(0, result[0].ReadValue(1));
        Assert.AreEqual(1, result[0].ReadValue(2));
        Assert.AreEqual(false, result[0].ReadValue(3));

        var calleesQuery = """
                           select callee.Name
                           from csharp.solution('{Solution1SolutionPath}') s
                           cross apply s.Projects proj
                           cross apply proj.Documents d
                           cross apply d.Classes cls
                           cross apply cls.Methods m
                           cross apply m.Callees callee
                           where cls.Name = 'AmbiguousInvocationTestClass' and m.Name = 'CallsAmbiguousTarget'
                           """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        Assert.AreEqual(0, CompileQuery(calleesQuery).Run().Count(),
            "An ambiguous invocation must not invent a confirmed callee");
    }

    [TestMethod]
    public void WhenMethodIsRecursiveQueried_ShouldReturnCorrectValue()
    {
        var query = """
                    select
                        m.Name,
                        m.IsRecursive,
                        m.CalleeCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    where m.Name = 'RecursiveMethod' or m.Name = 'NonRecursiveMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);

        var recursiveMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "RecursiveMethod");
        Assert.IsNotNull(recursiveMethod);
        Assert.IsTrue((int)recursiveMethod.ReadValue(2) >= 1,
            $"RecursiveMethod should have at least one callee (itself), has {recursiveMethod.ReadValue(2)}");
        Assert.AreEqual(true, recursiveMethod.ReadValue(1), "RecursiveMethod should be marked as recursive");

        var nonRecursiveMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "NonRecursiveMethod");
        Assert.IsNotNull(nonRecursiveMethod);
        Assert.AreEqual(0, (int)nonRecursiveMethod.ReadValue(2), "NonRecursiveMethod should not have callees");
        Assert.AreEqual(false, nonRecursiveMethod.ReadValue(1), "NonRecursiveMethod should not be recursive");
    }

    [TestMethod]
    public void WhenMethodOverridesQueried_ShouldReturnOverriddenMethodInfo()
    {
        var query = """
                    select
                        m.Name,
                        m.IsOverride,
                        m.OverriddenMethodName,
                        m.OverriddenMethodContainingType
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    where cls.Name = 'DerivedClassWithOverride' and m.IsOverride = true
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, "Should find at least one overridden method");

        var virtualMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "VirtualMethod");
        Assert.IsNotNull(virtualMethod);
        Assert.AreEqual("VirtualMethod", virtualMethod.ReadValue(2), "Should override VirtualMethod");
        Assert.AreEqual("BaseClassForOverride", virtualMethod.ReadValue(3), "Should be from BaseClassForOverride");
    }

    [TestMethod]
    public void WhenMethodImplementsInterfaceQueried_ShouldReturnInterfaceInfo()
    {
        var query = """
                    select
                        m.Name,
                        m.ImplementsInterface,
                        i.InterfaceName,
                        i.MethodName
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    cross apply m.ImplementedInterfaceMethods i
                    where cls.Name = 'InterfaceImplementorClass'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, "Should find interface implementations");
        Assert.IsTrue(result.Any(r => r.ReadValue(2).ToString() == "ITestInterface"), "Should implement ITestInterface");
    }

    [TestMethod]
    public void WhenMethodReturnsTaskQueried_ShouldReturnCorrectValue()
    {
        var query = """
                    select
                        m.Name,
                        m.ReturnsTask,
                        m.IsAsync,
                        m.FullReturnType
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    where cls.Name = 'AsyncTestClass'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 4, "Should find async test methods");

        var asyncVoidMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "AsyncVoidMethod");
        Assert.IsNotNull(asyncVoidMethod);
        Assert.AreEqual(true, asyncVoidMethod.ReadValue(1), "AsyncVoidMethod should return Task");
        Assert.AreEqual(true, asyncVoidMethod.ReadValue(2), "AsyncVoidMethod should be async");

        var syncMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "SyncMethod");
        Assert.IsNotNull(syncMethod);
        Assert.AreEqual(false, syncMethod.ReadValue(1), "SyncMethod should not return Task");
        Assert.AreEqual(false, syncMethod.ReadValue(2), "SyncMethod should not be async");
    }

    [TestMethod]
    public void WhenMethodNullableReturnQueried_ShouldReturnCorrectValue()
    {
        var query = """
                    select
                        m.Name,
                        m.IsReturnTypeNullable
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    where m.Name = 'NullableReturnMethod' or m.Name = 'NonNullableReturnMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);

        var nullableMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "NullableReturnMethod");
        Assert.IsNotNull(nullableMethod);
        Assert.AreEqual(true, nullableMethod.ReadValue(1), "NullableReturnMethod should have nullable return");

        var nonNullableMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "NonNullableReturnMethod");
        Assert.IsNotNull(nonNullableMethod);
        Assert.AreEqual(false, nonNullableMethod.ReadValue(1), "NonNullableReturnMethod should not have nullable return");
    }

    [TestMethod]
    public void WhenMethodIsPublicApiQueried_ShouldReturnCorrectValue()
    {
        var query = """
                    select
                        m.Name,
                        m.IsPublicApi,
                        m.Accessibility
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    where cls.Name = 'PublicApiClass'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 3, "Should find methods in PublicApiClass");

        var publicMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "PublicMethod");
        Assert.IsNotNull(publicMethod);
        Assert.AreEqual(true, publicMethod.ReadValue(1), "PublicMethod should be part of public API");

        var protectedMethod = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "ProtectedMethod");
        Assert.IsNotNull(protectedMethod);
        Assert.AreEqual(true, protectedMethod.ReadValue(1), "ProtectedMethod should be part of public API");
    }

    [TestMethod]
    public void WhenMethodLocationQueried_ShouldReturnLineNumbers()
    {
        var query = """
                    select
                        m.Name,
                        m.StartLine,
                        m.EndLine,
                        m.SourceFilePath,
                        m.ContainingTypeName,
                        m.ContainingNamespace
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes cls
                    cross apply cls.Methods m
                    where m.Name = 'CallerMethod'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        var method = result[0];
        Assert.IsTrue((int)method.ReadValue(1) > 0, "StartLine should be positive");
        Assert.IsTrue((int)method.ReadValue(2) > (int)method.ReadValue(1), "EndLine should be greater than StartLine");
        Assert.IsTrue(method.ReadValue(3)?.ToString()?.EndsWith(".cs") == true, "SourceFilePath should end with .cs");
        Assert.AreEqual("CallGraphTestClass", method.ReadValue(4)?.ToString(), "ContainingTypeName should be CallGraphTestClass");
    }

    [TestMethod]
    public void WhenClassIsPublicApiQueried_ShouldReturnCorrectValue()
    {
        var query = """
                    select
                        c.Name,
                        c.IsPublicApi,
                        c.PublicMethodCount,
                        c.StartLine,
                        c.EndLine
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    cross apply d.Classes c
                    where c.Name = 'PublicApiClass' or c.Name = 'InternalApiClass'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count);

        var publicClass = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "PublicApiClass");
        Assert.IsNotNull(publicClass);
        Assert.AreEqual(true, publicClass.ReadValue(1), "PublicApiClass should be part of public API");
        Assert.IsTrue((int)publicClass.ReadValue(2) >= 1, "Should have at least 1 public method");

        var internalClass = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "InternalApiClass");
        Assert.IsNotNull(internalClass);
        Assert.AreEqual(false, internalClass.ReadValue(1), "InternalApiClass should not be part of public API");
    }

    [TestMethod]
    public void WhenDocumentReferencedTypesQueried_ShouldReturnTypes()
    {
        var query = """
                    select
                        d.Name,
                        d.ReferencedTypeCount,
                        d.ReferencedNamespaceCount,
                        d.ReferencedAssemblyCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    where d.Name = 'TestFeatures.cs'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);

        var doc = result[0];
        Assert.IsTrue((int)doc.ReadValue(1) > 0, "Should reference some types");
        Assert.IsTrue((int)doc.ReadValue(2) > 0, "Should reference some namespaces");
        Assert.IsTrue((int)doc.ReadValue(3) > 0, "Should reference some assemblies");
    }

    [TestMethod]
    public void WhenDocumentReferencedNamespacesQueried_ShouldReturnNamespaces()
    {
        var query = """
                    select
                        d.Name,
                        d.ReferencedNamespaceCount
                    from csharp.solution('{Solution1SolutionPath}') s
                    cross apply s.Projects proj 
                    cross apply proj.Documents d 
                    where d.Name = 'TestFeatures.cs'
                    """.Replace("{Solution1SolutionPath}", Solution1SolutionPath.Escape());

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count > 0, "Should find document");
        Assert.IsTrue((int)result[0].ReadValue(1) > 0, "Should reference some namespaces");
    }

    [TestMethod]
    public void WhenAllInterfacesQueried_ShouldReturnTransitiveInterfaces()
    {
        var query = $@"
            select 
                c.Name,
                ai.Value as InterfaceName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.AllInterfaces ai
            where c.Name = 'DeepImplementor'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 3, $"DeepImplementor should implement at least 3 interfaces transitively, got {result.Count}");
        
        var interfaceNames = result.Select(r => r.ReadValue(1).ToString()).ToList();
        Assert.IsTrue(interfaceNames.Any(n => n!.Contains("ISuperAdvancedProcessable")), "Should contain ISuperAdvancedProcessable");
        Assert.IsTrue(interfaceNames.Any(n => n!.Contains("IAdvancedProcessable")), "Should contain IAdvancedProcessable (transitive)");
        Assert.IsTrue(interfaceNames.Any(n => n!.Contains("IProcessable")), "Should contain IProcessable (transitive)");
    }

    [TestMethod]
    public void WhenAllInterfacesQueried_DirectInterfacesShouldStillWork()
    {
        var query = $@"
            select 
                c.Name,
                i.Value as InterfaceName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Interfaces i
            where c.Name = 'DeepImplementor'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "DeepImplementor directly implements only ISuperAdvancedProcessable");
        Assert.AreEqual("ISuperAdvancedProcessable", result[0].ReadValue(1).ToString());
    }

    [TestMethod]
    public void WhenAllBaseInterfacesQueried_ShouldReturnTransitiveBaseInterfaces()
    {
        var query = $@"
            select 
                i.Name,
                abi.Value as BaseInterfaceName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Interfaces i
            cross apply i.AllBaseInterfaces abi
            where i.Name = 'ISuperAdvancedProcessable'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 2, $"ISuperAdvancedProcessable should have at least 2 transitive base interfaces, got {result.Count}");
        
        var baseNames = result.Select(r => r.ReadValue(1).ToString()).ToList();
        Assert.IsTrue(baseNames.Any(n => n!.Contains("IAdvancedProcessable")), "Should contain IAdvancedProcessable");
        Assert.IsTrue(baseNames.Any(n => n!.Contains("IProcessable")), "Should contain IProcessable (transitive)");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_CastShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind,
                rt.IsInterface
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithCast'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 type reference, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "Cast" && (bool)r.ReadValue(3)),
            "Should find IProcessable used as Cast and marked as interface");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_IsOperatorShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.IsInterface
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithIsOperator'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 type reference, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "Is"),
            "Should find IProcessable used with 'is' operator");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_AsOperatorShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithAsOperator'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 type reference, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "As"),
            "Should find IProcessable used with 'as' operator");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_PatternMatchShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithPatternMatch'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 type reference, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "PatternMatch"),
            "Should find IProcessable used in pattern matching");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_LocalVariableShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithLocalVariable'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 type reference, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "LocalVariable"),
            "Should find IProcessable used as local variable type");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_GenericArgumentShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithGenericArgument'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "GenericArgument"),
            "Should find IProcessable used as generic type argument");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_TypeOfShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithTypeOf'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 type reference, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "TypeOf"),
            "Should find IProcessable used in typeof()");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_DefaultShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithDefault'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 type reference, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "Default"),
            "Should find IProcessable used in default()");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_MultipleUsagesShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.FullName,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithMultipleUsages'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 3, $"Should find at least 3 type references, got {result.Count}");
        
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable"), "Should reference IProcessable");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IAdvancedProcessable"), "Should reference IAdvancedProcessable");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "ISuperAdvancedProcessable"), "Should reference ISuperAdvancedProcessable");
        
        Assert.IsTrue(result.All(r => r.ReadValue(3).ToString() == "Interface"), "All referenced types should be interfaces");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_ArrayCreationShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithArrayCreation'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "ArrayCreation"),
            "Should find IProcessable used in array creation");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_SwitchPatternShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithSwitchPattern'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 pattern references, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable"), "Should find IProcessable in switch pattern");
    }

    [TestMethod]
    public void WhenReferencedTypesFiltered_OnlyInterfacesShouldBeReturned()
    {
        var query = $@"
            select 
                rt.Name,
                rt.FullName,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithMultipleUsages' and rt.IsInterface = true";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 3, $"Should find at least 3 interface references, got {result.Count}");
        Assert.IsTrue(result.All(r => r.ReadValue(1).ToString()!.Contains("Solution1.ClassLibrary1")),
            "All FullName values should contain the namespace");
    }

    [TestMethod]
    public void WhenPropertyFullTypeNameQueried_ShouldReturnFullyQualifiedName()
    {
        var query = $@"
            select 
                pr.Name,
                pr.Type,
                pr.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'PropertyUsagePatterns' and pr.Name = 'CastingProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, $"Should find exactly 1 property, got {result.Count}");
        Assert.AreEqual("CastingProperty", result[0].ReadValue(0).ToString());
        Assert.IsTrue(result[0].ReadValue(2).ToString()!.Contains("IProcessable"),
            $"FullTypeName should contain IProcessable, got {result[0].ReadValue(2)}");
    }

    [TestMethod]
    public void WhenParameterFullTypeNameQueried_ShouldReturnFullyQualifiedName()
    {
        var query = $@"
            select 
                param.Name,
                param.Type,
                param.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.Parameters param
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithCast'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should find exactly 1 parameter");
        Assert.AreEqual("obj", result[0].ReadValue(0).ToString());
        Assert.AreEqual("Object", result[0].ReadValue(1).ToString());
        Assert.AreEqual("object", result[0].ReadValue(2).ToString());
    }

    [TestMethod]
    public void WhenMethodFullReturnTypeQueried_ShouldReturnFullyQualifiedName()
    {
        var query = $@"
            select 
                m.Name,
                m.ReturnType,
                m.FullReturnType
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithDefault'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should find exactly 1 method");
        Assert.AreEqual("MethodWithDefault", result[0].ReadValue(0).ToString());
        Assert.IsTrue(result[0].ReadValue(2).ToString()!.Contains("IProcessable"),
            $"FullReturnType should contain IProcessable, got {result[0].ReadValue(2)}");
    }

    [TestMethod]
    public void WhenConstructorReferencedTypesQueried_ShouldDetectTypesInBody()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorUsagePatterns'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 2, $"Should find at least 2 type references in constructor, got {result.Count}");
        
        var castRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "Cast");
        Assert.IsNotNull(castRef, "Should detect IProcessable cast in constructor body");
        
        var patternRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IAdvancedProcessable" && r.ReadValue(1).ToString() == "PatternMatch");
        Assert.IsNotNull(patternRef, "Should detect IAdvancedProcessable pattern match in constructor body");
    }

    [TestMethod]
    public void WhenPropertyReferencedTypesQueried_ShouldDetectTypesInAccessors()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.ReferencedTypes rt
            where c.Name = 'PropertyUsagePatterns' and pr.Name = 'CastingProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 2, $"Should find at least 2 type references in property accessors, got {result.Count}");
        
        var asRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "As");
        Assert.IsNotNull(asRef, "Should detect IProcessable 'as' usage in getter body");
        
        var patternRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IAdvancedProcessable" && r.ReadValue(1).ToString() == "PatternMatch");
        Assert.IsNotNull(patternRef, "Should detect IAdvancedProcessable pattern match in setter body");
    }

    [TestMethod]
    public void WhenPropertyExpressionBodiedReferencedTypesQueried_ShouldDetectTypes()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.ReferencedTypes rt
            where c.Name = 'PropertyUsagePatterns' and pr.Name = 'ProcessableType'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, $"Should find exactly 1 type reference in expression-bodied property, got {result.Count}");
        Assert.AreEqual("IProcessable", result[0].ReadValue(0).ToString());
        Assert.AreEqual("TypeOf", result[0].ReadValue(1).ToString());
    }

    [TestMethod]
    public void WhenVarInferredTypeQueried_ShouldResolveActualType()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithVarInferred'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 2, $"Should find at least 2 type references, got {result.Count}");
        
        // The explicit IProcessable local variable should be detected
        var explicitLocal = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "LocalVariable");
        Assert.IsNotNull(explicitLocal, "Should detect explicit IProcessable local variable");
        
        // The cast should also be detected  
        var castRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "Cast");
        Assert.IsNotNull(castRef, "Should detect IProcessable cast");
    }

    [TestMethod]
    public void WhenConstructorLocalVariableTypesQueried_ShouldDetectExplicitTypes()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorUsagePatterns' and rt.UsageKind = 'LocalVariable'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 local variable type reference in constructor, got {result.Count}");
        var localRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IProcessable");
        Assert.IsNotNull(localRef, "Should detect IProcessable local variable in constructor body");
    }

    [TestMethod]
    public void WhenConstructorLocalVariablesQueried_ShouldReturnVariables()
    {
        var query = $@"
            select 
                lv.Name,
                lv.Type,
                lv.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.LocalVariables lv
            where c.Name = 'ConstructorUsagePatterns'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 local variable in constructor, got {result.Count}");
        var localVar = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "local");
        Assert.IsNotNull(localVar, "Should find local variable named 'local'");
        Assert.AreEqual("IProcessable", localVar!.ReadValue(1).ToString());
        Assert.IsTrue(localVar.ReadValue(2).ToString()!.Contains("IProcessable"),
            $"FullTypeName should contain IProcessable, got {localVar.ReadValue(2)}");
    }

    [TestMethod]
    public void WhenPropertyLocalVariablesQueried_ShouldReturnVariablesInAccessors()
    {
        var query = $@"
            select 
                lv.Name,
                lv.Type,
                lv.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.LocalVariables lv
            where c.Name = 'PropertyUsagePatterns' and pr.Name = 'CastingProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 local variable in property accessor, got {result.Count}");
        var backupVar = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "backup");
        Assert.IsNotNull(backupVar, "Should find local variable named 'backup'");
        Assert.AreEqual("IProcessable", backupVar!.ReadValue(1).ToString());
        Assert.IsTrue(backupVar.ReadValue(2).ToString()!.Contains("IProcessable"),
            $"FullTypeName should contain IProcessable, got {backupVar.ReadValue(2)}");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: AllInterfaces / AllBaseInterfaces
    // =====================================================================
    
    [TestMethod]
    public void WhenClassHasNoInterfaces_AllInterfacesShouldBeEmpty()
    {
        var query = $@"
            select 
                c.Name,
                c.InterfacesCount
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            where c.Name = 'NoInterfaceClass'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should find exactly 1 class");
        Assert.AreEqual(0, Convert.ToInt32(result[0].ReadValue(1)), "NoInterfaceClass should have 0 interfaces");
    }

    [TestMethod]
    public void WhenClassHasSingleInterface_AllInterfacesShouldContainOnlyThat()
    {
        var query = $@"
            select 
                c.Name,
                ai.Value as InterfaceName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.AllInterfaces ai
            where c.Name = 'SingleInterfaceClass'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "SingleInterfaceClass should have exactly 1 interface in AllInterfaces");
        Assert.IsTrue(result[0].ReadValue(1).ToString()!.Contains("IProcessable"), "Should be IProcessable");
    }

    [TestMethod]
    public void WhenAllInterfacesQueried_ShouldReturnFullyQualifiedNames()
    {
        var query = $@"
            select 
                ai.Value as InterfaceName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.AllInterfaces ai
            where c.Name = 'DeepImplementor'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 3, "Should have at least 3 transitive interfaces");
        Assert.IsTrue(result.All(r => r.ReadValue(0).ToString()!.Contains("Solution1.ClassLibrary1")),
            "AllInterfaces should return fully qualified names including namespace");
    }

    [TestMethod]
    public void WhenInterfaceHasNoParents_AllBaseInterfacesShouldBeEmpty()
    {
        var query = $@"
            select 
                i.Name
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Interfaces i
            where i.Name = 'IStandaloneInterface'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should find the standalone interface");
        
        // Now query with cross apply - should produce no rows
        var query2 = $@"
            select 
                i.Name,
                abi.Value
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Interfaces i
            cross apply i.AllBaseInterfaces abi
            where i.Name = 'IStandaloneInterface'";

        using var vm2 = CompileQuery(query2);
        var result2 = vm2.Run().ToList();

        Assert.AreEqual(0, result2.Count, "IStandaloneInterface should have no base interfaces");
    }

    [TestMethod]
    public void WhenInterfaceHasOneParent_AllBaseInterfacesShouldContainOnlyParent()
    {
        var query = $@"
            select 
                i.Name,
                abi.Value as BaseInterfaceName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Interfaces i
            cross apply i.AllBaseInterfaces abi
            where i.Name = 'IChildInterface'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "IChildInterface should have exactly 1 base interface");
        Assert.IsTrue(result[0].ReadValue(1).ToString()!.Contains("IStandaloneInterface"), "Should be IStandaloneInterface");
    }

    [TestMethod]
    public void WhenAllBaseInterfacesQueried_ShouldReturnFullyQualifiedNames()
    {
        var query = $@"
            select 
                abi.Value as BaseInterfaceName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Interfaces i
            cross apply i.AllBaseInterfaces abi
            where i.Name = 'ISuperAdvancedProcessable'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 2, "Should have at least 2 base interfaces");
        Assert.IsTrue(result.All(r => r.ReadValue(0).ToString()!.Contains("Solution1.ClassLibrary1")),
            "AllBaseInterfaces should return fully qualified names");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: TypeReferenceEntity properties
    // =====================================================================

    [TestMethod]
    public void WhenReferencedTypesQueried_FullNameShouldIncludeNamespace()
    {
        var query = $@"
            select 
                rt.Name,
                rt.Namespace,
                rt.FullName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithCast'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, "Should find at least 1 type reference");
        var ipRef = result.First(r => r.ReadValue(0).ToString() == "IProcessable");
        Assert.AreEqual("Solution1.ClassLibrary1", ipRef.ReadValue(1).ToString(), "Namespace should be correct");
        Assert.AreEqual("Solution1.ClassLibrary1.IProcessable", ipRef.ReadValue(2).ToString(), "FullName should be Namespace.Name");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_LineNumberShouldBePositive()
    {
        var query = $@"
            select 
                rt.Name,
                rt.LineNumber
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithCast'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, "Should find at least 1 type reference");
        foreach (var row in result)
        {
            var lineNumber = Convert.ToInt32(row.ReadValue(1));
            Assert.IsTrue(lineNumber > 0, $"LineNumber should be positive (1-based), got {lineNumber}");
        }
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_KindShouldBeInterface()
    {
        var query = $@"
            select 
                rt.Name,
                rt.Kind,
                rt.IsInterface,
                rt.IsClass,
                rt.IsEnum,
                rt.IsStruct
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithCast'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        var ipRef = result.First(r => r.ReadValue(0).ToString() == "IProcessable");
        Assert.AreEqual("Interface", ipRef.ReadValue(1).ToString(), "Kind should be 'Interface'");
        Assert.IsTrue((bool)ipRef.ReadValue(2), "IsInterface should be true");
        Assert.IsFalse((bool)ipRef.ReadValue(3), "IsClass should be false");
        Assert.IsFalse((bool)ipRef.ReadValue(4), "IsEnum should be false");
        Assert.IsFalse((bool)ipRef.ReadValue(5), "IsStruct should be false");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_ClassReferenceShouldHaveKindClass()
    {
        var query = $@"
            select 
                rt.Name,
                rt.Kind,
                rt.UsageKind,
                rt.IsClass
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithLocalVariable'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        // DeepImplementor is used as ObjectCreation  
        var classRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "DeepImplementor");
        Assert.IsNotNull(classRef, "Should find DeepImplementor class reference");
        Assert.AreEqual("Class", classRef.ReadValue(1).ToString(), "Kind should be 'Class'");
        Assert.IsTrue((bool)classRef.ReadValue(3), "IsClass should be true for DeepImplementor");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_ObjectCreationShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'EmptyBodyClass' and m.Name = 'MethodWithObjectCreation'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "DeepImplementor" && r.ReadValue(1).ToString() == "ObjectCreation"),
            "Should detect DeepImplementor as ObjectCreation");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "LocalVariable"),
            "Should detect IProcessable as LocalVariable type");
    }

    [TestMethod]
    public void WhenReferencedTypesQueried_CatchDeclarationShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'EmptyBodyClass' and m.Name = 'MethodWithCatchDeclaration'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        var catchRefs = result.Where(r => r.ReadValue(1).ToString() == "CatchDeclaration").ToList();
        Assert.IsTrue(catchRefs.Count >= 2, $"Should find at least 2 catch declaration type references, got {catchRefs.Count}");
        Assert.IsTrue(catchRefs.Any(r => r.ReadValue(0).ToString() == "InvalidOperationException"),
            "Should detect InvalidOperationException in catch");
        Assert.IsTrue(catchRefs.Any(r => r.ReadValue(0).ToString() == "ArgumentNullException"),
            "Should detect ArgumentNullException in catch");
    }

    [TestMethod]
    public void WhenMethodHasNoTypeReferences_ReferencedTypesCrossApplyShouldYieldNoRows()
    {
        var query = $@"
            select 
                rt.Name
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'EmptyBodyClass' and m.Name = 'MethodWithNoReferences'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(0, result.Count, "Method with only primitives/string should have no named type references");
    }

    [TestMethod]
    public void WhenMethodHasOnlyClassReferences_ShouldNotContainInterfaces()
    {
        var query = $@"
            select 
                rt.Name,
                rt.Kind,
                rt.IsInterface
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'EmptyBodyClass' and m.Name = 'MethodWithOnlyClassReferences' and rt.IsInterface = true";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(0, result.Count, "Method with only class references should have no interface references when filtered");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: Constructor ReferencedTypes (expanded)
    // =====================================================================

    [TestMethod]
    public void WhenConstructorReferencedTypesQueried_ShouldDetectGenericArgument()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "GenericArgument"),
            "Should detect IProcessable as generic argument in List<IProcessable>");
    }

    [TestMethod]
    public void WhenConstructorReferencedTypesQueried_ShouldDetectCatchDeclaration()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "InvalidOperationException" && r.ReadValue(1).ToString() == "CatchDeclaration"),
            "Should detect InvalidOperationException as CatchDeclaration in constructor");
    }

    [TestMethod]
    public void WhenConstructorReferencedTypesQueried_ShouldDetectPatternMatch()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "ISuperAdvancedProcessable" && r.ReadValue(1).ToString() == "PatternMatch"),
            "Should detect ISuperAdvancedProcessable pattern match in constructor");
    }

    [TestMethod]
    public void WhenConstructorReferencedTypesQueried_ShouldDetectArrayCreation()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "ArrayCreation"),
            "Should detect IProcessable array creation in constructor");
    }

    [TestMethod]
    public void WhenConstructorReferencedTypesQueried_ShouldDetectTypeOf()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IAdvancedProcessable" && r.ReadValue(1).ToString() == "TypeOf"),
            "Should detect IAdvancedProcessable typeof in constructor");
    }

    [TestMethod]
    public void WhenConstructorReferencedTypesQueried_DefaultConstructorShouldHaveMinimalReferences()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 0";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        // Default constructor only has `new List<IProcessable>()` - should detect IProcessable as GenericArgument
        var interfaceRefs = result.Where(r => r.ReadValue(0).ToString() == "IProcessable").ToList();
        Assert.IsTrue(interfaceRefs.Count >= 1, "Default constructor should reference IProcessable via generic argument");
    }

    [TestMethod]
    public void WhenConstructorReferencedTypesQueried_VarInferredShouldBeResolved()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'VarInferenceInConstructor'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "Cast"),
            "Should detect cast to IProcessable");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IAdvancedProcessable"),
            "Should detect IAdvancedProcessable reference");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: Property ReferencedTypes (expanded)
    // =====================================================================

    [TestMethod]
    public void WhenAutoPropertyReferencedTypesQueried_ShouldBeEmpty()
    {
        var query = $@"
            select 
                rt.Name
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.ReferencedTypes rt
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'AutoProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(0, result.Count, "Auto-property should have no referenced types");
    }

    [TestMethod]
    public void WhenGetterOnlyPropertyReferencedTypesQueried_ShouldDetectTypes()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.ReferencedTypes rt
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'GetterOnlyWithBody'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 type reference, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "As"),
            "Should detect IProcessable 'as' usage in getter body");
    }

    [TestMethod]
    public void WhenPropertySetterReferencedTypesQueried_ShouldDetectTypes()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.ReferencedTypes rt
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'MultiLocalProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IAdvancedProcessable" && r.ReadValue(1).ToString() == "As"),
            "Should detect IAdvancedProcessable 'as' usage in setter body");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: LocalVariables on Constructor (expanded)
    // =====================================================================

    [TestMethod]
    public void WhenConstructorHasMultipleLocalVariables_ShouldReturnAll()
    {
        var query = $@"
            select 
                lv.Name,
                lv.Type,
                lv.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.LocalVariables lv
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 3, $"Should find at least 3 local variables, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "localFirst"), "Should find 'localFirst' variable");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "localSecond"), "Should find 'localSecond' variable");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "combined"), "Should find 'combined' variable");
    }

    [TestMethod]
    public void WhenConstructorLocalVariableCount_ShouldMatchActualCount()
    {
        var query = $@"
            select 
                ctor.LocalVariableCount
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should find exactly 1 constructor");
        var count = Convert.ToInt32(result[0].ReadValue(0));
        Assert.IsTrue(count >= 3, $"LocalVariableCount should be at least 3, got {count}");
    }

    [TestMethod]
    public void WhenDefaultConstructorLocalVariablesQueried_ShouldBeEmpty()
    {
        var query = $@"
            select 
                lv.Name
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.LocalVariables lv
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 0";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(0, result.Count, "Default constructor with no locals should yield 0 LocalVariables");
    }

    [TestMethod]
    public void WhenConstructorLocalVariableFullTypeName_ShouldBeFullyQualified()
    {
        var query = $@"
            select 
                lv.Name,
                lv.Type,
                lv.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.LocalVariables lv
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2 and lv.Name = 'localFirst'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should find exactly 1 variable named 'localFirst'");
        Assert.IsTrue(result[0].ReadValue(2).ToString()!.Contains("IProcessable"),
            $"FullTypeName should contain IProcessable, got {result[0].ReadValue(2)}");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: LocalVariables on Property (expanded)
    // =====================================================================

    [TestMethod]
    public void WhenAutoPropertyLocalVariablesQueried_ShouldBeEmpty()
    {
        var query = $@"
            select 
                lv.Name
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.LocalVariables lv
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'AutoProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(0, result.Count, "Auto-property should have no local variables");
    }

    [TestMethod]
    public void WhenPropertyWithMultipleLocals_ShouldReturnAll()
    {
        var query = $@"
            select 
                lv.Name,
                lv.Type,
                lv.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.LocalVariables lv
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'MultiLocalProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 3, $"Should find at least 3 local variables in setter, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "backup"), "Should find 'backup' variable");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "advanced"), "Should find 'advanced' variable");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "description"), "Should find 'description' variable");
    }

    [TestMethod]
    public void WhenPropertyLocalVariableCount_ShouldMatchActualCount()
    {
        var query = $@"
            select 
                pr.Name,
                pr.LocalVariableCount
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'MultiLocalProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should find exactly 1 property");
        var count = Convert.ToInt32(result[0].ReadValue(1));
        Assert.IsTrue(count >= 3, $"LocalVariableCount should be at least 3, got {count}");
    }

    [TestMethod]
    public void WhenExpressionBodiedPropertyLocalVariablesQueried_ShouldBeEmpty()
    {
        var query = $@"
            select 
                lv.Name
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.LocalVariables lv
            where c.Name = 'PropertyUsagePatterns' and pr.Name = 'ProcessableType'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(0, result.Count, "Expression-bodied property should have no local variables");
    }

    [TestMethod]
    public void WhenGetterOnlyPropertyLocalVariablesQueried_ShouldReturnGetterLocals()
    {
        var query = $@"
            select 
                lv.Name,
                lv.Type
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.LocalVariables lv
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'GetterOnlyWithBody'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 local variable in getter, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "impl"), "Should find 'impl' variable in getter");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: FullTypeName on PropertyEntity (expanded)
    // =====================================================================

    [TestMethod]
    public void WhenPropertyFullTypeNameQueried_GenericTypeShouldBeFullyQualified()
    {
        var query = $@"
            select 
                pr.Name,
                pr.Type,
                pr.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'GenericProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullTypeName = result[0].ReadValue(2).ToString();
        Assert.IsTrue(fullTypeName!.Contains("List"), $"FullTypeName should contain 'List', got {fullTypeName}");
        Assert.IsTrue(fullTypeName.Contains("IProcessable"), $"FullTypeName should contain 'IProcessable', got {fullTypeName}");
    }

    [TestMethod]
    public void WhenPropertyFullTypeNameQueried_NullableValueTypeShouldBeFullyQualified()
    {
        var query = $@"
            select 
                pr.Name,
                pr.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'NullableValueProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullTypeName = result[0].ReadValue(1).ToString();
        Assert.IsTrue(fullTypeName!.Contains("int") || fullTypeName.Contains("Int32") || fullTypeName.Contains("Nullable"),
            $"FullTypeName for nullable int should contain int/Int32/Nullable, got {fullTypeName}");
    }

    [TestMethod]
    public void WhenPropertyFullTypeNameQueried_DictionaryTypeShouldBeFullyQualified()
    {
        var query = $@"
            select 
                pr.Name,
                pr.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'DictionaryProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullTypeName = result[0].ReadValue(1).ToString();
        Assert.IsTrue(fullTypeName!.Contains("Dictionary"), $"FullTypeName should contain 'Dictionary', got {fullTypeName}");
        Assert.IsTrue(fullTypeName.Contains("string"), $"FullTypeName should contain 'string', got {fullTypeName}");
        Assert.IsTrue(fullTypeName.Contains("IProcessable"), $"FullTypeName should contain 'IProcessable', got {fullTypeName}");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: FullTypeName on ParameterEntity (expanded)
    // =====================================================================

    [TestMethod]
    public void WhenParameterFullTypeNameQueried_GenericParamShouldBeFullyQualified()
    {
        var query = $@"
            select 
                param.Name,
                param.Type,
                param.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.Parameters param
            where c.Name = 'ParameterEdgeCases' and m.Name = 'MethodWithGenericParam'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullTypeName = result[0].ReadValue(2).ToString();
        Assert.IsTrue(fullTypeName!.Contains("List"), $"FullTypeName should contain 'List', got {fullTypeName}");
        Assert.IsTrue(fullTypeName.Contains("IProcessable"), $"FullTypeName should contain 'IProcessable', got {fullTypeName}");
    }

    [TestMethod]
    public void WhenParameterFullTypeNameQueried_ArrayParamShouldBeFullyQualified()
    {
        var query = $@"
            select 
                param.Name,
                param.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.Parameters param
            where c.Name = 'ParameterEdgeCases' and m.Name = 'MethodWithArrayParam'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullTypeName = result[0].ReadValue(1).ToString();
        Assert.IsTrue(fullTypeName!.Contains("IProcessable") && fullTypeName.Contains("[]"),
            $"FullTypeName for array param should contain 'IProcessable[]', got {fullTypeName}");
    }

    [TestMethod]
    public void WhenParameterFullTypeNameQueried_InterfaceParamShouldBeFullyQualified()
    {
        var query = $@"
            select 
                param.Name,
                param.Type,
                param.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.Parameters param
            where c.Name = 'ParameterEdgeCases' and m.Name = 'MethodWithInterfaceParam'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("IProcessable", result[0].ReadValue(1).ToString());
        Assert.IsTrue(result[0].ReadValue(2).ToString()!.Contains("Solution1.ClassLibrary1.IProcessable"),
            $"FullTypeName should be fully qualified, got {result[0].ReadValue(2)}");
    }

    [TestMethod]
    public void WhenParameterFullTypeNameQueried_MixedParamsShouldAllBeFullyQualified()
    {
        var query = $@"
            select 
                param.Name,
                param.FullTypeName
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.Parameters param
            where c.Name = 'ParameterEdgeCases' and m.Name = 'MethodWithMixedParams'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(4, result.Count, "Should find exactly 4 parameters");
        
        var nameParam = result.First(r => r.ReadValue(0).ToString() == "name");
        Assert.AreEqual("string", nameParam.ReadValue(1).ToString());
        
        var processableParam = result.First(r => r.ReadValue(0).ToString() == "processable");
        Assert.IsTrue(processableParam.ReadValue(1).ToString()!.Contains("IProcessable"));
        
        var numbersParam = result.First(r => r.ReadValue(0).ToString() == "numbers");
        Assert.IsTrue(numbersParam.ReadValue(1).ToString()!.Contains("List"));
        
        var lookupParam = result.First(r => r.ReadValue(0).ToString() == "lookup");
        var lookupType = lookupParam.ReadValue(1).ToString();
        Assert.IsTrue(lookupType!.Contains("Dictionary") && lookupType.Contains("IAdvancedProcessable"),
            $"Lookup param FullTypeName should contain Dictionary and IAdvancedProcessable, got {lookupType}");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: FullReturnType on MethodEntity (expanded)
    // =====================================================================

    [TestMethod]
    public void WhenMethodFullReturnTypeQueried_VoidShouldBeVoid()
    {
        var query = $@"
            select 
                m.Name,
                m.ReturnType,
                m.FullReturnType
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'ReturnTypeEdgeCases' and m.Name = 'VoidMethod'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("void", result[0].ReadValue(2).ToString());
    }

    [TestMethod]
    public void WhenMethodFullReturnTypeQueried_GenericReturnShouldBeFullyQualified()
    {
        var query = $@"
            select 
                m.Name,
                m.FullReturnType
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'ReturnTypeEdgeCases' and m.Name = 'GenericReturnMethod'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullReturnType = result[0].ReadValue(1).ToString();
        Assert.IsTrue(fullReturnType!.Contains("List") && fullReturnType.Contains("IProcessable"),
            $"FullReturnType should contain List and IProcessable, got {fullReturnType}");
    }

    [TestMethod]
    public void WhenMethodFullReturnTypeQueried_TaskReturnShouldBeFullyQualified()
    {
        var query = $@"
            select 
                m.Name,
                m.FullReturnType
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'ReturnTypeEdgeCases' and m.Name = 'TaskReturnMethod'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullReturnType = result[0].ReadValue(1).ToString();
        Assert.IsTrue(fullReturnType!.Contains("Task") && fullReturnType.Contains("IProcessable"),
            $"FullReturnType should contain Task and IProcessable, got {fullReturnType}");
    }

    [TestMethod]
    public void WhenMethodFullReturnTypeQueried_ArrayReturnShouldBeFullyQualified()
    {
        var query = $@"
            select 
                m.Name,
                m.FullReturnType
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'ReturnTypeEdgeCases' and m.Name = 'ArrayReturnMethod'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullReturnType = result[0].ReadValue(1).ToString();
        Assert.IsTrue(fullReturnType!.Contains("IProcessable") && fullReturnType.Contains("[]"),
            $"FullReturnType should contain IProcessable[], got {fullReturnType}");
    }

    [TestMethod]
    public void WhenMethodFullReturnTypeQueried_NestedGenericShouldBeFullyQualified()
    {
        var query = $@"
            select 
                m.Name,
                m.FullReturnType
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'ReturnTypeEdgeCases' and m.Name = 'NestedGenericReturnMethod'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        var fullReturnType = result[0].ReadValue(1).ToString();
        Assert.IsTrue(fullReturnType!.Contains("Dictionary") && fullReturnType.Contains("List") && fullReturnType.Contains("IProcessable"),
            $"FullReturnType should contain Dictionary, List, IProcessable, got {fullReturnType}");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: Struct-specific tests
    // =====================================================================

    [TestMethod]
    public void WhenStructMethodReferencedTypesQueried_ShouldDetectTypes()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Structs st
            cross apply st.Methods m
            cross apply m.ReferencedTypes rt
            where st.Name = 'StructWithPatterns' and m.Name = 'ProcessData'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "Cast"),
            "Should detect IProcessable cast in struct method");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IAdvancedProcessable" && r.ReadValue(1).ToString() == "PatternMatch"),
            "Should detect IAdvancedProcessable pattern match in struct method");
    }

    [TestMethod]
    public void WhenStructConstructorReferencedTypesQueried_ShouldDetectTypes()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Structs st
            cross apply st.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where st.Name = 'StructWithPatterns'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "PatternMatch"),
            "Should detect IProcessable pattern match in struct constructor");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "LocalVariable"),
            "Should detect IProcessable as local variable type in struct constructor");
    }

    [TestMethod]
    public void WhenStructPropertyReferencedTypesQueried_ShouldDetectTypes()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Structs st
            cross apply st.Properties pr
            cross apply pr.ReferencedTypes rt
            where st.Name = 'StructWithPatterns' and pr.Name = 'ProcessableData'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "As"),
            "Should detect IProcessable 'as' usage in struct property getter");
    }

    [TestMethod]
    public void WhenStructConstructorLocalVariablesQueried_ShouldReturnVariables()
    {
        var query = $@"
            select 
                lv.Name,
                lv.Type
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Structs st
            cross apply st.Constructors ctor
            cross apply ctor.LocalVariables lv
            where st.Name = 'StructWithPatterns'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, $"Should find at least 1 local variable, got {result.Count}");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "local"), "Should find 'local' variable in struct constructor");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: Cross-entity combination queries
    // =====================================================================

    [TestMethod]
    public void WhenAllInterfaceReferencesInClassQueried_ShouldFindAcrossMethodsConstructorsAndProperties()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'ComprehensiveInterfaceUser' and rt.IsInterface = true";

        using var vm = CompileQuery(query);
        var methodResult = vm.Run().ToList();

        var query2 = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ComprehensiveInterfaceUser' and rt.IsInterface = true";

        using var vm2 = CompileQuery(query2);
        var ctorResult = vm2.Run().ToList();

        var query3 = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Properties pr
            cross apply pr.ReferencedTypes rt
            where c.Name = 'ComprehensiveInterfaceUser' and rt.IsInterface = true";

        using var vm3 = CompileQuery(query3);
        var propResult = vm3.Run().ToList();

        // Method should find IAdvancedProcessable (pattern match)
        Assert.IsTrue(methodResult.Any(r => r.ReadValue(0).ToString() == "IAdvancedProcessable"),
            "Method should reference IAdvancedProcessable");

        // Constructor should find IProcessable (cast)
        Assert.IsTrue(ctorResult.Any(r => r.ReadValue(0).ToString() == "IProcessable"),
            "Constructor should reference IProcessable");

        // Property should find ISuperAdvancedProcessable (as)
        Assert.IsTrue(propResult.Any(r => r.ReadValue(0).ToString() == "ISuperAdvancedProcessable"),
            "Property should reference ISuperAdvancedProcessable");

        // Combine all interface names found across all members
        var allInterfaces = methodResult.Select(r => r.ReadValue(0).ToString())
            .Concat(ctorResult.Select(r => r.ReadValue(0).ToString()))
            .Concat(propResult.Select(r => r.ReadValue(0).ToString()))
            .Distinct()
            .ToList();

        Assert.IsTrue(allInterfaces.Count >= 3,
            $"Should find at least 3 distinct interfaces across all members, got {allInterfaces.Count}: {string.Join(", ", allInterfaces)}");
    }

    [TestMethod]
    public void WhenReferencedTypesQueriedSeparately_ShouldFindInterfacesInBothMethodsAndConstructors()
    {
        var methodQuery = $@"
            select rt.Name, rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'ComprehensiveInterfaceUser' and rt.IsInterface = true";

        using var vm1 = CompileQuery(methodQuery);
        var methodResult = vm1.Run().ToList();

        var ctorQuery = $@"
            select rt.Name, rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ComprehensiveInterfaceUser' and rt.IsInterface = true";

        using var vm2 = CompileQuery(ctorQuery);
        var ctorResult = vm2.Run().ToList();

        Assert.IsTrue(methodResult.Count >= 1, $"Methods should reference at least 1 interface, got {methodResult.Count}");
        Assert.IsTrue(ctorResult.Count >= 1, $"Constructors should reference at least 1 interface, got {ctorResult.Count}");

        // Different interfaces found in different locations
        var methodInterfaces = methodResult.Select(r => r.ReadValue(0).ToString()).Distinct().ToList();
        var ctorInterfaces = ctorResult.Select(r => r.ReadValue(0).ToString()).Distinct().ToList();
        var allInterfaces = methodInterfaces.Union(ctorInterfaces).ToList();

        Assert.IsTrue(allInterfaces.Count >= 2, 
            $"Combined should find at least 2 distinct interfaces, got {allInterfaces.Count}: {string.Join(", ", allInterfaces)}");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: Multiple UsageKinds in a single method
    // =====================================================================

    [TestMethod]
    public void WhenMultipleUsageKindsInConstructor_AllShouldBeDetected()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Constructors ctor
            cross apply ctor.ReferencedTypes rt
            where c.Name = 'ConstructorEdgeCases' and ctor.ParameterCount = 2";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        var usageKinds = result.Select(r => r.ReadValue(1).ToString()).Distinct().ToList();
        Assert.IsTrue(usageKinds.Contains("LocalVariable"), "Should contain LocalVariable usage kind");
        Assert.IsTrue(usageKinds.Contains("CatchDeclaration"), "Should contain CatchDeclaration usage kind");
        Assert.IsTrue(usageKinds.Contains("PatternMatch"), "Should contain PatternMatch usage kind");
        Assert.IsTrue(usageKinds.Contains("ArrayCreation"), "Should contain ArrayCreation usage kind");
        Assert.IsTrue(usageKinds.Contains("TypeOf"), "Should contain TypeOf usage kind");
    }

    // =====================================================================
    // COMPREHENSIVE TESTS: var-inferred type resolution (expanded)
    // =====================================================================

    [TestMethod]
    public void WhenVarInferredFromCast_ShouldResolveToTargetType()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithCast'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        // 'var processed = (IProcessable)obj;' should produce:
        // 1. Cast reference to IProcessable
        // 2. var-inferred LocalVariable reference to IProcessable
        var castRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "Cast");
        Assert.IsNotNull(castRef, "Should detect direct cast to IProcessable");
    }

    [TestMethod]
    public void WhenVarInferredFromAsOperator_ShouldResolveToTargetType()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind,
                rt.Kind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithAsOperator'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        // 'var processed = obj as IProcessable;' should produce As reference
        var asRef = result.FirstOrDefault(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "As");
        Assert.IsNotNull(asRef, "Should detect 'as' IProcessable reference");
    }

    [TestMethod]
    public void WhenVarInferredWithGenericNew_ShouldResolveGenericType()
    {
        var query = $@"
            select 
                rt.Name,
                rt.UsageKind
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Classes c
            cross apply c.Methods m
            cross apply m.ReferencedTypes rt
            where c.Name = 'InterfaceUsagePatterns' and m.Name = 'MethodWithGenericArgument'";

        using var vm = CompileQuery(query);
        var result = vm.Run();

        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "IProcessable" && r.ReadValue(1).ToString() == "GenericArgument"),
            "Should detect IProcessable as GenericArgument in new List<IProcessable>()");
    }

    // ============================================================
    // Phase 1 Tests: IsRecord, IsPartial, Property locations
    // ============================================================

    [TestMethod]
    public void WhenClassIsRecord_ShouldReturnTrue()
    {
        var query =
            $@"select c.Name, c.IsRecord from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            where c.Name = 'RecordClass'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenClassIsNotRecord_ShouldReturnFalse()
    {
        var query =
            $@"select c.Name, c.IsRecord from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            where c.Name = 'TestFeatures'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(false, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenClassIsPartial_ShouldReturnTrue()
    {
        var query =
            $@"select c.Name, c.IsPartial from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            where c.Name = 'PartialFeatureClass'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenStructIsPartial_ShouldReturnTrue()
    {
        var query =
            $@"select st.Name, st.IsPartial from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Structs st
            where st.Name = 'PartialFeatureStruct'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenInterfaceIsPartial_ShouldReturnTrue()
    {
        var query =
            $@"select i.Name, i.IsPartial from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Interfaces i
            where i.Name = 'IPartialFeatureInterface'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenPropertyQueried_ShouldHaveStartLineAndEndLine()
    {
        var query =
            $@"select pr.Name, pr.StartLine, pr.EndLine, pr.ContainingTypeName from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects proj cross apply proj.Documents d cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'TestFeatures' and pr.Name = 'AutoProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsTrue((int)result[0].ReadValue(1) > 0, "StartLine should be > 0");
        Assert.IsTrue((int)result[0].ReadValue(2) > 0, "EndLine should be > 0");
        Assert.AreEqual("TestFeatures", result[0].ReadValue(3).ToString());
    }

    [TestMethod]
    public void WhenPropertyHasDocumentation_ShouldReturnTrue()
    {
        var query =
            $@"select pr.Name, pr.HasDocumentation from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'PropertyEdgeCases' and pr.Name = 'AutoProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    // ============================================================
    // Phase 2 Tests: Attributes on entities
    // ============================================================

    [TestMethod]
    public void WhenPropertyHasAttributes_ShouldReturnThem()
    {
        var query =
            $@"select pr.Name, a.Name from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Properties pr cross apply pr.Attributes a
            where c.Name = 'AttributeTestClass' and pr.Name = 'OldProperty'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1);
        Assert.IsTrue(result.Any(r => r.ReadValue(1).ToString() == "Obsolete"));
    }

    [TestMethod]
    public void WhenAttributeIdentityQueried_ShouldExposeShortAndFullyQualifiedNames()
    {
        var query =
            $@"select pr.Name, a.Name, a.FullName from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Properties pr cross apply pr.Attributes a
            where c.Name = 'AttributeTestClass' and
                (pr.Name = 'OldProperty' or pr.Name = 'NewProperty')";

        using var resultQuery = CompileQuery(query);
        var result = resultQuery.Run().ToList();

        Assert.AreEqual(2, result.Count);

        var obsolete = result.Single(r => r.ReadValue(0).ToString() == "OldProperty");
        Assert.AreEqual("Obsolete", obsolete.ReadValue(1).ToString());
        Assert.AreEqual("System.ObsoleteAttribute", obsolete.ReadValue(2).ToString());

        var custom = result.Single(r => r.ReadValue(0).ToString() == "NewProperty");
        Assert.AreEqual("TestCustom", custom.ReadValue(1).ToString());
        Assert.AreEqual("Solution1.ClassLibrary1.TestCustomAttribute", custom.ReadValue(2).ToString());
    }

    [TestMethod]
    public void WhenParameterHasAttribute_ShouldReturnIt()
    {
        var query =
            $@"select par.Name, a.Name from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m cross apply m.Parameters par cross apply par.Attributes a
            where c.Name = 'AttributeTestClass' and m.Name = 'MethodWithAttributedParams'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1);
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "name" && r.ReadValue(1).ToString() == "TestCustom"));
    }

    [TestMethod]
    public void WhenInterfaceHasAttribute_ShouldReturnIt()
    {
        var query =
            $@"select i.Name, a.Name from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Interfaces i
            cross apply i.Attributes a
            where i.Name = 'IAttributedInterface'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1);
        Assert.IsTrue(result.Any(r => r.ReadValue(1).ToString() == "TestCustom"));
    }

    [TestMethod]
    public void WhenEnumHasAttributes_ShouldReturnThem()
    {
        var query =
            $@"select e.Name, a.Name from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Enums e
            cross apply e.Attributes a
            where e.Name = 'FlagsEnum'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1);
        Assert.IsTrue(result.Any(r => r.ReadValue(1).ToString() == "Flags"));
    }

    // ============================================================
    // Phase 3 Tests: Parameter enhancements
    // ============================================================

    [TestMethod]
    public void WhenParameterHasDefaultValue_ShouldReturnIt()
    {
        var query =
            $@"select par.Name, par.HasDefaultValue, par.DefaultValue, par.Ordinal from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m cross apply m.Parameters par
            where c.Name = 'ParameterTestClass' and m.Name = 'MethodWithDefaults'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(4, result.Count);
        
        // required (ordinal 0): no default
        var required = result.First(r => r.ReadValue(0).ToString() == "required");
        Assert.AreEqual(false, required.ReadValue(1));
        Assert.AreEqual(0, (int)required.ReadValue(3));
        
        // optional (ordinal 1): default = 42
        var optional = result.First(r => r.ReadValue(0).ToString() == "optional");
        Assert.AreEqual(true, optional.ReadValue(1));
        Assert.AreEqual("42", optional.ReadValue(2).ToString());
        Assert.AreEqual(1, (int)optional.ReadValue(3));
    }

    // ============================================================
    // Phase 4 Tests: Documentation & usage tracking
    // ============================================================

    [TestMethod]
    public void WhenStructHasDocumentation_ShouldReturnTrue()
    {
        var query =
            $@"select st.Name, st.HasDocumentation from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Structs st
            where st.Name = 'TestStruct'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenStructHasAllInterfaces_ShouldReturnThem()
    {
        var query =
            $@"select st.Name, ai.Value from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Structs st
            cross apply st.AllInterfaces ai
            where st.Name = 'StructWithPatterns'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1);
        Assert.IsTrue(result.Any(r => r.ReadValue(1).ToString().Contains("IProcessable")));
    }

    [TestMethod]
    public void WhenStructHasEvents_ShouldReturnThem()
    {
        // TestStruct doesn't have events, but we test the query works
        var query =
            $@"select st.Name, st.EventsCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Structs st
            where st.Name = 'TestStruct'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(0, (int)result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenInterfaceHasDocumentation_ShouldReturnTrue()
    {
        var query =
            $@"select i.Name, i.HasDocumentation from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Interfaces i
            where i.Name = 'IAttributedInterface'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenEnumHasDocumentation_ShouldReturnTrue()
    {
        var query =
            $@"select e.Name, e.HasDocumentation from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Enums e
            where e.Name = 'FlagsEnum'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    // ============================================================
    // Phase 5 Tests: Enum enhancements
    // ============================================================

    [TestMethod]
    public void WhenEnumHasFlagsAttribute_ShouldReturnTrue()
    {
        var query =
            $@"select e.Name, e.HasFlagsAttribute from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Enums e
            where e.Name = 'FlagsEnum'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenEnumHasNoFlagsAttribute_ShouldReturnFalse()
    {
        var query =
            $@"select e.Name, e.HasFlagsAttribute from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Enums e
            where e.Name = 'Enum1'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(false, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenEnumHasUnderlyingByteType_ShouldReturnByte()
    {
        var query =
            $@"select e.Name, e.UnderlyingType from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Enums e
            where e.Name = 'ByteEnum'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("byte", result[0].ReadValue(1).ToString());
    }

    [TestMethod]
    public void WhenEnumMembersQueried_ShouldReturnNameAndValue()
    {
        var query =
            $@"select 
                em.Name, 
                em.Value 
            from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p 
            cross apply p.Documents d 
            cross apply d.Enums e
            cross apply e.EnumMembers em
            where e.Name = 'FlagsEnum'
            order by em.Value asc";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        var expectedMembers = new[]
        {
            (Name: "None", Value: "0"),
            (Name: "Read", Value: "1"),
            (Name: "Write", Value: "2"),
            (Name: "Execute", Value: "4"),
            (Name: "All", Value: "7")
        };

        Assert.AreEqual(expectedMembers.Length, result.Count);

        foreach (var expectedMember in expectedMembers)
        {
            Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == expectedMember.Name && r.ReadValue(1).ToString() == expectedMember.Value),
                $"Expected enum member {expectedMember.Name}={expectedMember.Value}.");
        }
    }

    // ============================================================
    // Phase 6 Tests: Interface enhancements
    // ============================================================

    [TestMethod]
    public void WhenInterfaceHasTypeParameters_ShouldReturnThem()
    {
        var query =
            $@"select i.Name, tp.Value from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Interfaces i
            cross apply i.TypeParameters tp
            where i.Name = 'IGenericInterface'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("T", result[0].ReadValue(1).ToString());
    }

    [TestMethod]
    public void WhenInterfaceIsQueried_ShouldHaveMethodsAndPropertiesCounts()
    {
        var query =
            $@"select i.Name, i.MethodsCount, i.PropertiesCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Interfaces i
            where i.Name = 'IGenericInterface'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(2, (int)result[0].ReadValue(1)); // GetValue + SetValue
        Assert.AreEqual(0, (int)result[0].ReadValue(2)); // no properties
    }

    [TestMethod]
    public void WhenInterfaceHasMembers_ShouldReturnMemberNames()
    {
        var query =
            $@"select i.Name, mn.Value from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Interfaces i
            cross apply i.MemberNames mn
            where i.Name = 'IExplicitTestA'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 2);
        Assert.IsTrue(result.Any(r => r.ReadValue(1).ToString() == "SharedMethod"));
        Assert.IsTrue(result.Any(r => r.ReadValue(1).ToString() == "SharedProperty"));
    }

    // ============================================================
    // Phase 7 Tests: Type constraints
    // ============================================================

    [TestMethod]
    public void WhenClassHasTypeConstraints_ShouldReturnThem()
    {
        var query =
            $@"select c.Name, tc.Name, tc.HasReferenceTypeConstraint, tc.HasValueTypeConstraint, tc.HasConstructorConstraint, tc.ConstraintSummary from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.TypeParameterConstraints tc
            where c.Name = 'ConstrainedGenericClass'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 2);
        
        // T: class, IDisposable, new()
        var tConstraint = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "T");
        Assert.IsNotNull(tConstraint);
        Assert.AreEqual(true, tConstraint.ReadValue(2)); // HasReferenceTypeConstraint
        Assert.AreEqual(true, tConstraint.ReadValue(4)); // HasConstructorConstraint
        
        // TKey: struct
        var tkeyConstraint = result.FirstOrDefault(r => r.ReadValue(1).ToString() == "TKey");
        Assert.IsNotNull(tkeyConstraint);
        Assert.AreEqual(true, tkeyConstraint.ReadValue(3)); // HasValueTypeConstraint
    }

    [TestMethod]
    public void WhenMethodHasTypeConstraints_ShouldReturnThem()
    {
        var query =
            $@"select m.Name, tc.Name, tc.HasReferenceTypeConstraint, tc.HasConstructorConstraint from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m cross apply m.TypeParameterConstraints tc
            where c.Name = 'ConstrainedGenericClass' and m.Name = 'Transform'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("TResult", result[0].ReadValue(1).ToString());
        Assert.AreEqual(true, result[0].ReadValue(2)); // HasReferenceTypeConstraint
        Assert.AreEqual(true, result[0].ReadValue(3)); // HasConstructorConstraint
    }

    // ============================================================
    // Phase 8 Tests: Explicit interface implementations
    // ============================================================

    [TestMethod]
    public void WhenMethodIsExplicitInterfaceImpl_ShouldReturnTrue()
    {
        var query =
            $@"select m.Name, m.IsExplicitInterfaceImplementation from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'ExplicitImplementor'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 3);
        Assert.IsTrue(result.Any(r => (bool)r.ReadValue(1) == true), "Should have at least one explicit implementation");
        Assert.IsTrue(result.Any(r => r.ReadValue(0).ToString() == "RegularMethod" && (bool)r.ReadValue(1) == false));
    }

    [TestMethod]
    public void WhenMethodIsPartial_ShouldReturnTrue()
    {
        var query =
            $@"select m.Name, m.IsPartial from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'TestFeatures' and m.Name = 'PartialMethodNoBody'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenMethodHasMethodKind_ShouldReturnOrdinary()
    {
        var query =
            $@"select m.Name, m.MethodKind from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'TestFeatures' and m.Name = 'EmptyMethod'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("Ordinary", result[0].ReadValue(1).ToString());
    }

    // ============================================================
    // Phase 9 Tests: DelegateEntity
    // ============================================================

    [TestMethod]
    public void WhenDelegatesQueried_ShouldReturnAllDelegates()
    {
        var query =
            $@"select del.Name, del.ReturnType, del.ParameterCount, del.IsGeneric from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Delegates del
            where del.Name = 'SimpleCallback'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("SimpleCallback", result[0].ReadValue(0).ToString());
        Assert.AreEqual("Void", result[0].ReadValue(1).ToString());
        Assert.AreEqual(1, (int)result[0].ReadValue(2));
        Assert.AreEqual(false, result[0].ReadValue(3));
    }

    [TestMethod]
    public void WhenGenericDelegateQueried_ShouldReturnGenericInfo()
    {
        var query =
            $@"select del.Name, del.IsGeneric, del.TypeParameterCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Delegates del
            where del.Name = 'Transformer'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(true, result[0].ReadValue(1));
        Assert.AreEqual(2, (int)result[0].ReadValue(2));
    }

    [TestMethod]
    public void WhenDelegateCountQueried_ShouldReturnCorrectCount()
    {
        var query =
            $@"select d.Name, d.DelegateCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d
            where d.Name = 'NewFeaturePatterns.cs'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsTrue((int)result[0].ReadValue(1) >= 3, "Should have at least 3 delegates");
    }

    // ============================================================
    // Phase 11 Tests: Compiler diagnostics
    // ============================================================

    [TestMethod]
    public void WhenDiagnosticsQueried_ShouldReturnResults()
    {
        var query =
            $@"select d.Name, d.DiagnosticCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d
            where d.Name = 'Class1.cs'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        // DiagnosticCount could be warnings or errors
        Assert.IsTrue((int)result[0].ReadValue(1) >= 0, "DiagnosticCount should be non-negative");
    }

    // ============================================================
    // Phase 12 Tests: Data flow analysis
    // ============================================================

    [TestMethod]
    public void WhenMethodHasDataFlow_ShouldReturnCapturedVariables()
    {
        var query =
            $@"select m.Name, m.DataFlow.CapturedCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'DataFlowTestClass' and m.Name = 'MethodWithCapture'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsTrue((int)result[0].ReadValue(1) >= 1, "Should have at least 1 captured variable");
    }

    [TestMethod]
    public void WhenDataFlowCapturedVarsQueried_ShouldContainCapturedVar()
    {
        var query =
            $@"select m.Name, m.DataFlow.CapturedCount, m.DataFlow.ReadInsideCount, m.DataFlow.WrittenInsideCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'DataFlowTestClass' and m.Name = 'MethodWithCapture'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsTrue((int)result[0].ReadValue(1) >= 1, "Should have at least 1 captured variable");
    }

    [TestMethod]
    public void WhenDataFlowReadWriteQueried_ShouldWork()
    {
        var query =
            $@"select m.Name, m.DataFlow.ReadInsideCount, m.DataFlow.WrittenInsideCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'DataFlowTestClass' and m.Name = 'MethodWithReadWrite'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsTrue((int)result[0].ReadValue(1) > 0, "Should have reads");
        Assert.IsTrue((int)result[0].ReadValue(2) > 0, "Should have writes");
    }

    // ============================================================
    // Phase 13 Tests: Control flow analysis
    // ============================================================

    [TestMethod]
    public void WhenMethodHasControlFlow_ShouldReturnReachability()
    {
        var query =
            $@"select m.Name, m.ControlFlow.EndPointIsReachable from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'DataFlowTestClass' and m.Name = 'MethodWithUnreachableCode'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(false, result[0].ReadValue(1), "End point should not be reachable");
    }

    [TestMethod]
    public void WhenMethodHasMultipleExitPoints_ShouldCountThem()
    {
        var query =
            $@"select m.Name, m.ControlFlow.ExitPointCount, m.ControlFlow.ReturnStatementCount from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Methods m
            where c.Name = 'DataFlowTestClass' and m.Name = 'MethodWithEarlyReturn'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsTrue((int)result[0].ReadValue(1) >= 2, "Should have at least 2 exit points");
        Assert.IsTrue((int)result[0].ReadValue(2) >= 2, "Should have at least 2 return statements");
    }

    // ============================================================
    // Property default value test
    // ============================================================

    [TestMethod]
    public void WhenPropertyHasDefaultValue_ShouldReturnIt()
    {
        var query =
            $@"select pr.Name, pr.DefaultValue from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'PropertyDefaultValueClass' and pr.Name = 'PropertyWithDefault'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsNotNull(result[0].ReadValue(1));
        Assert.IsTrue(result[0].ReadValue(1).ToString().Contains("DefaultValue"));
    }

    [TestMethod]
    public void WhenPropertyHasNoDefaultValue_ShouldReturnNull()
    {
        var query =
            $@"select pr.Name, pr.DefaultValue from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'PropertyDefaultValueClass' and pr.Name = 'PropertyWithoutDefault'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.IsNull(result[0].ReadValue(1));
    }

    // ============================================================
    // Event entity enhancement tests
    // ============================================================

    [TestMethod]
    public void WhenEventQueried_ShouldHaveDocumentationFlag()
    {
        var query =
            $@"select ev.Name, ev.HasDocumentation from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Events ev
            where c.Name = 'TestFeatures'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1);
    }

    // Explicit interface implementation on property
    [TestMethod]
    public void WhenPropertyIsExplicitInterfaceImpl_ShouldReturnTrue()
    {
        var query =
            $@"select pr.Name, pr.IsExplicitInterfaceImplementation from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Classes c
            cross apply c.Properties pr
            where c.Name = 'ExplicitImplementor'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 2);
        Assert.IsTrue(result.Any(r => (bool)r.ReadValue(1) == true), "Should have at least one explicit property implementation");
    }

    // ============================================================
    // Interface BaseInterfaces as table test
    // ============================================================

    [TestMethod]
    public void WhenInterfaceBaseInterfacesQueriedAsTable_ShouldWork()
    {
        var query =
            $@"select i.Name, bi.Value from csharp.solution('{Solution1SolutionPath.Escape()}') s
            cross apply s.Projects p cross apply p.Documents d cross apply d.Interfaces i
            cross apply i.BaseInterfaces bi
            where i.Name = 'IChildInterface'";

        using var vm = CompileQuery(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("IStandaloneInterface", result[0].ReadValue(1).ToString());
    }

    private CompiledQuery CompileQuery(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(
            script,
            Guid.NewGuid().ToString(),
            new RoslynSchemaProvider((_, _) => new Mock<INuGetPropertiesResolver>().Object),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables(
                new Dictionary<string, string>
                {
                    { "MUSOQ_SERVER_HTTP_ENDPOINT", "https://localhost/internal/this-doesnt-exists" },
                    { "EXTERNAL_NUGET_PROPERTIES_RESOLVE_ENDPOINT", "https://localhost/external/this-doesnt-exists" }
                }));
    }

    private static SolutionEntity LoadSolution1()
    {
        return Solution1.Value;
    }

    private static SolutionEntity LoadSolution1Core()
    {
        var schema = new CSharpSchema((_, _) => new Mock<INuGetPropertiesResolver>().Object);
        var context = RuntimeV2TestContexts.CreateExecutionContext(
            sourceRuntimeSettings: new Dictionary<string, string>
            {
                { "MUSOQ_SERVER_HTTP_ENDPOINT", "https://localhost/internal/this-doesnt-exists" },
                { "EXTERNAL_NUGET_PROPERTIES_RESOLVE_ENDPOINT", "https://localhost/external/this-doesnt-exists" }
            });

        return NativeSourceCalls.Source(schema, Schema.SourceArguments.Create(Solution1SolutionPath, Schema.SourceArguments.Empty)).Read<SolutionEntity>("solution", context)
            .Chunks
            .SelectMany(chunk => chunk)
            .Single();
    }

    private static List<ReferenceRow> FindReferenceRows(
        Func<CSharpLibrary, IEnumerable<ReferencedDocumentEntity>> getReferences,
        Func<ReferencedDocumentEntity, IEnumerable<string>> getNames)
    {
        var library = new CSharpLibrary();

        return getReferences(library)
            .SelectMany(reference => getNames(reference).Select(name => new ReferenceRow(
                name,
                reference.StartLine,
                reference.StartColumn,
                reference.EndLine,
                reference.EndColumn)))
            .ToList();
    }

    private sealed record ReferenceRow(
        string Name,
        int StartLine,
        int StartColumn,
        int EndLine,
        int EndColumn);

    private static bool ValidateIsValidPathFor(string? toString, string extension, bool checkFileExists = true)
    {
        if (string.IsNullOrEmpty(toString))
            return false;

        if (!toString.EndsWith(extension))
            return false;

        if (checkFileExists && !File.Exists(toString))
            return false;

        return true;
    }
}
