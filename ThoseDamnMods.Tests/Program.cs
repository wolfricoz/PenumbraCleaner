using System;

namespace ThoseDamnMods.Tests;

public static class Program
{
    public static int Main(string[] args)
    {
        PathRuleTests.Run();
        MetaParserTests.Run();
        CategoriserTests.Run();
        AgeBucketTests.Run();
        UsageTests.Run();
        GuardTests.Run();
        DuplicateTests.Run();
        OrganiseTests.Run();
        CleanupTests.Run();
        ArchiveTests.Run();
        DesignTests.Run();
        ArchitectureTest.Run();
        LabelTest.Run();
        PriorUseTests.Run();
        BackupRecordTests.Run();

        // Optional: point this at a real Penumbra mod root to parse the whole library. Not part of
        // the normal run, because it needs a library and takes seconds rather than milliseconds.
        foreach (var arg in args)
        {
            if (arg.StartsWith("--library=", StringComparison.OrdinalIgnoreCase))
                LibrarySmokeTest.Run(arg["--library=".Length..]);

            if (arg.StartsWith("--glamourer=", StringComparison.OrdinalIgnoreCase))
                DesignSmokeTest.Run(arg["--glamourer=".Length..]);
        }

        return Harness.Report();
    }
}
