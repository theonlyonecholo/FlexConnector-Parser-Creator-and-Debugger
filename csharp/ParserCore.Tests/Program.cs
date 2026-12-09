using ParserCore.Tests;

// Console runner: prints one PASS/FAIL line per check. `dotnet test` runs the same cases through ConnectorParserStudio.Tests.
int passed = 0, failed = 0;
foreach (var test in CoreSuite.Cases)
{
    try
    {
        test.Body();
        passed++;
        Console.WriteLine("PASS " + test.Name);
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine("FAIL " + test.Name + ": " + ex.Message);
    }
}
Environment.ExitCode = failed == 0 ? 0 : 1;
Console.WriteLine($"{passed} tests passed, {failed} failed; exit code {Environment.ExitCode}.");
