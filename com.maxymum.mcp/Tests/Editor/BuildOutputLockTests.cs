// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks a lock on the verify build's output DLL is not read as a compile error. The lock
    /// gives MSB3027 and MSB3021 errors and MSB3026 and MSB3061 retry warnings, copied verbatim below.
    /// </summary>
    [TestFixture]
    public class BuildOutputLockTests
    {
        private const string Targets = @"C:\Program Files\dotnet\sdk\10.0.100\Microsoft.Common.CurrentVersion.targets";
        private const string Proj = @"[C:\Proj\Assembly-CSharp-Editor.MaxymumVerify.csproj]";
        private const string Obj = "Temp/MaxymumMcp/verify/obj/Assembly-CSharp-Editor/Assembly-CSharp-Editor.dll";
        private const string Bin = "Temp/MaxymumMcp/verify/bin/Assembly-CSharp-Editor/Assembly-CSharp-Editor.dll";

        // A property, because the statics sweep counts any static field as state.
        private static string LockOutput =>
            Targets + $"(4919,5): warning MSB3026: Could not copy \"{Obj}\" to \"{Bin}\". Beginning retry 1 in 1000ms. The process cannot access the file '{Bin}' because it is being used by another process. The file is locked by: \"pwsh (1234)\" {Proj}\n" +
            Targets + $"(6011,5): warning MSB3061: Unable to delete file \"{Bin}\". The process cannot access the file because it is being used by another process. {Proj}\n" +
            Targets + $"(4919,5): error MSB3027: Could not copy \"{Obj}\" to \"{Bin}\". Exceeded retry count of 10. Failed. The file is locked by: \"pwsh (1234)\" {Proj}\n" +
            Targets + $"(4919,5): error MSB3021: Unable to copy file \"{Obj}\" to \"{Bin}\". The process cannot access the file '{Bin}' because it is being used by another process. {Proj}\n";

        private static DotnetBuilder.BuildResult Parse(string output)
        {
            var r = new DotnetBuilder.BuildResult { Success = false, ExitCode = 1, Output = output };
            DotnetBuilder.AddDiagnostics(r, output);
            return r;
        }

        [Test]
        public void TheLockOutputProducesNoCompileErrors()
        {
            var r = Parse(LockOutput);

            Assert.AreEqual(0, r.Errors.Count,
                "a file lock on the build's output was parsed as a compile error: " + string.Join(" | ", r.Errors.ConvertAll(e => e.Code)));
            Assert.AreEqual(0, r.Warnings.Count, "lock-retry noise leaked into the warnings");
            Assert.AreEqual(4, r.OutputFileLocks.Count, "the lock diagnostics were dropped rather than kept apart");
        }

        [Test]
        public void TheBatchReportSaysTheCodeCompiledAndDoesNotAskForAFix()
        {
            var batch = BatchResult.FromDotnet(Parse(LockOutput));

            Assert.AreEqual(0, batch.ErrorCount, batch.FormattedBlock);
            StringAssert.DoesNotContain("COMPILE ERRORS", batch.FormattedBlock,
                "the model is told to fix code that compiled");
            StringAssert.Contains("NOT a problem in your code", batch.FormattedBlock,
                "the lock is hidden instead of explained, so a stale build output passes unremarked");
        }

        [Test]
        public void ARealCompileErrorNextToALockIsStillACompileError()
        {
            var output = LockOutput
                + @"C:\Proj\Assets\Editor\Broken.cs(3,14): error CS1002: ; expected " + Proj + "\n";
            var r = Parse(output);

            Assert.AreEqual(1, r.Errors.Count, "a genuine compile error was swallowed with the locks");
            Assert.AreEqual("CS1002", r.Errors[0].Code);
            var batch = BatchResult.FromDotnet(r);
            StringAssert.Contains("COMPILE ERRORS (1)", batch.FormattedBlock, batch.FormattedBlock);
        }

        [Test]
        public void CompilerWriteFailuresCountAsLocksAndOrdinaryErrorsDoNot()
        {
            Assert.IsTrue(DotnetBuilder.IsOutputFileLock("CS2012",
                "Cannot open 'obj/x.dll' for writing -- 'The process cannot access the file'"));
            Assert.IsTrue(DotnetBuilder.IsOutputFileLock("CS0016", "Could not write to output file"));
            Assert.IsTrue(DotnetBuilder.IsOutputFileLock("MSB9999", "... because it is being used by another process."),
                "a lock worded the standard way under an unlisted code must still be recognised");

            Assert.IsFalse(DotnetBuilder.IsOutputFileLock("CS0103", "The name 'x' does not exist in the current context"));
            Assert.IsFalse(DotnetBuilder.IsOutputFileLock("CS1002", "; expected"));
        }
    }
}
