// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

using FluentAssertions;
using FluentAssertions.Execution;

using Microsoft.CodeAnalysis.BinaryParsers;
using Microsoft.CodeAnalysis.IL;
using Microsoft.CodeAnalysis.IL.Rules;
using Microsoft.CodeAnalysis.IL.Sdk;
using Microsoft.CodeAnalysis.Sarif;
using Microsoft.CodeAnalysis.Sarif.Driver;
using Microsoft.CodeAnalysis.Sarif.Readers;
using Microsoft.CodeAnalysis.Sarif.VersionOne;
using Microsoft.CodeAnalysis.Sarif.Visitors;

using Moq;

using Xunit;

namespace Microsoft.CodeAnalysis.BinSkim.Driver
{
    public class AnalyzeCommandTests
    {
        [Fact]
        public void AnalyzeCommand_ReadSarifLog_ShouldBeAbleToReadOneZeroZero()
        {
            string sarifLogPath = Path.Combine(BaselineTestDataDirectory, "Expected", "Binskim.empty.v1.0.0.sarif");
            var fileSystem = new Mock<IFileSystem>();
            string content = File.ReadAllText(sarifLogPath);
            byte[] byteArray = Encoding.UTF8.GetBytes(content);

            fileSystem
                .Setup(f => f.FileOpenRead(It.IsAny<string>()))
                .Returns(new MemoryStream(byteArray));
            SarifLog sarifLog = ReadSarifLog(fileSystem: fileSystem.Object, Guid.NewGuid().ToString(), Sarif.SarifVersion.OneZeroZero);
            sarifLog.Version.Should().Be(Sarif.SarifVersion.Current);
            sarifLog.Runs[0].Tool.Driver.Name.Should().NotBeEmpty();
            sarifLog.Runs[0].Results.Should().BeEmpty();
        }

        [Fact]
        public void AnalyzeCommand_ReadSarifLog_ShouldBeAbleToReadCurrent()
        {
            string sarifLogPath = Path.Combine(BaselineTestDataDirectory, "Expected", "Binskim.linux-x64.dll.sarif");

            SarifLog sarifLog = ReadSarifLog(fileSystem: null, sarifLogPath, Sarif.SarifVersion.Current);
            sarifLog.Version.Should().Be(Sarif.SarifVersion.Current);
            sarifLog.Runs[0].Tool.Driver.Name.Should().NotBeEmpty();
            sarifLog.Runs[0].Results.Should().NotBeEmpty();
        }

        [Fact]
        public void AnalyzeCommand_ShouldThrowWithNoTargetFile()
        {
            var options = new AnalyzeOptions();
            var command = new MultithreadedAnalyzeCommand();
            Assert.Throws<ArgumentNullException>(() => command.Run(options));
        }

        [Fact]
        public void AnalyzeCommand_ShouldThrowWithVersionOne()
        {
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new string[] { "dummy.dll" },
                SarifOutputVersion = Sarif.SarifVersion.OneZeroZero
            };
            var command = new MultithreadedAnalyzeCommand();
            command.UnitTestOutputVersion = Sarif.SarifVersion.OneZeroZero;

            Assert.Throws<InvalidOperationException>(() => command.Run(options));
        }

        [Fact]
        public void AnalyzeCommand_ShouldNotThrowWithSupportedTrace()
        {
            IEnumerable<string> allSupportedDefaultTraces = Enum.GetValues(typeof(DefaultTraces)).Cast<DefaultTraces>()
                                                            .Where(e => e != DefaultTraces.None)
                                                            .Select(e => e.ToString());
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new string[] { GetThisTestAssemblyFilePath() },
                Trace = allSupportedDefaultTraces.Append(nameof(Traces.PdbLoad))
            };

            var command = new MultithreadedAnalyzeCommand
            {
                UnitTestOutputVersion = Sarif.SarifVersion.Current
            };

            BinaryAnalyzerContext context = null;
            int result = command.Run(options, ref context);
            context.Traces.Should().HaveCount(allSupportedDefaultTraces.Count());
            context.TracePdbLoads.Should().BeTrue();
            context.RuntimeExceptions.Should().BeNull();
            result.Should().Be(0);
        }

        [Fact]
        public void AnalyzeCommand_DeterminismTest()
        {
            if (!PlatformSpecificHelpers.RunningOnWindows()) { return; }

            WindowsBinaryAndPdbSkimmerBase.s_PdbExceptions.Clear();
            string fileName = Path.Combine(Path.GetTempPath(), "AnalyzeCommand_DeterminismTest.sarif");
            string pathDeterminismTest = Path.Combine(TestData, "PE", "Determinism", "*.exe");
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new string[] {
                    pathDeterminismTest
                },
                Level = new[] { FailureLevel.Error, FailureLevel.Warning, FailureLevel.Note, FailureLevel.None },
                Kind = new[] { ResultKind.Fail, ResultKind.Pass },
                OutputFilePath = fileName,
                OutputFileOptions = new[] { FilePersistenceOptions.ForceOverwrite },
                Recurse = true,
                Threads = 10,
                IgnorePdbLoadError = false,
                DataToInsert = new[] { OptionallyEmittedData.Hashes }
            };
            var command = new MultithreadedAnalyzeCommand();
            command.Run(options);
            var log = SarifLog.Load(fileName);
            log.Runs[0].Invocations[0].ToolConfigurationNotifications.Count.Should().Be(3);
            log.Runs[0].Invocations[0].ToolConfigurationNotifications.Count(t => t.Message.Text.Contains("E_PDB_FORMAT")).Should().Be(1);
            log.Runs[0].Invocations[0].ToolConfigurationNotifications.Count(t => t.Message.Text.Contains("E_OUTOFMEMORY")).Should().Be(1);
            log.Runs[0].Invocations[0].ToolConfigurationNotifications.Count(t => t.Message.Text.Contains("E_PDB_NOT_FOUND")).Should().Be(1);
        }

        [Fact]
        public void AnalyzeCommand_IgnoreExceptionInReadingPeFiles()
        {
            if (!PlatformSpecificHelpers.RunningOnWindows()) { return; }
            string fileName = Path.Combine(Path.GetTempPath(), "AnalyzeCommand_IgnoreExceptionInCanAnalyzeErrorTest.sarif");
            string pathDeterminismTest = Path.Combine(TestData, "PE", "PELoadErrors", "*.exe");
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new string[] {
                    pathDeterminismTest
                },
                Level = new[] { FailureLevel.Error, FailureLevel.Warning, FailureLevel.Note, FailureLevel.None },
                Kind = new[] { ResultKind.Fail, ResultKind.Pass },
                OutputFilePath = fileName,
                OutputFileOptions = new[] { FilePersistenceOptions.ForceOverwrite },
                Recurse = true,
                Threads = 10,
                IgnorePELoadError = true,
                DataToInsert = new[] { OptionallyEmittedData.Hashes }
            };
            var command = new MultithreadedAnalyzeCommand();
            command.Run(options);
            var log = SarifLog.Load(fileName);
            log.Runs[0].Invocations[0].ToolConfigurationNotifications.Count(t => t.Message.Text.Contains("System.InvalidOperationException: RVA does not belong to any section")).Should().Be(4);
        }

        [Fact]
        public void AnalyzeCommand_NotIgnoreExceptionInReadingPeFiles()
        {
            if (!PlatformSpecificHelpers.RunningOnWindows()) { return; }
            string fileName = Path.Combine(Path.GetTempPath(), "AnalyzeCommand_IgnoreExceptionInCanAnalyzeErrorTest.sarif");
            string pathDeterminismTest = Path.Combine(TestData, "PE", "PELoadErrors", "*.exe");
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new string[] {
                    pathDeterminismTest
                },
                Level = new[] { FailureLevel.Error, FailureLevel.Warning, FailureLevel.Note, FailureLevel.None },
                Kind = new[] { ResultKind.Fail, ResultKind.Pass },
                OutputFilePath = fileName,
                OutputFileOptions = new[] { FilePersistenceOptions.ForceOverwrite },
                Recurse = true,
                Threads = 10,
                IgnorePELoadError = false,
                DataToInsert = new[] { OptionallyEmittedData.Hashes }
            };
            var command = new MultithreadedAnalyzeCommand();
            command.Run(options);
            var log = SarifLog.Load(fileName);
            log.Runs[0].Invocations[0].ToolExecutionNotifications.Count(t => t.Exception.Kind.Equals("InvalidOperationException")).Should().Be(4);
        }

        [Fact]
        public void AnalyzeCommand_ZeroByteTest()
        {
            string fileName = Path.Combine(Path.GetTempPath(), "AnalyzeCommand_ZeroByteTest.sarif");
            string pathDeterminismTest = Path.Combine(TestData, "Invalid", "ZeroByte", "*");
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new string[] {
                    pathDeterminismTest
                },
                Level = new[] { FailureLevel.Error, FailureLevel.Warning, FailureLevel.Note, FailureLevel.None },
                Kind = new[] { ResultKind.Fail, ResultKind.Pass },
                OutputFilePath = fileName,
                OutputFileOptions = new[] { FilePersistenceOptions.ForceOverwrite },
                Recurse = true,
                Threads = 10,
                IgnorePdbLoadError = true,
                DataToInsert = new[] { OptionallyEmittedData.Hashes }
            };
            var command = new MultithreadedAnalyzeCommand();

            command.Run(options);
            var log = SarifLog.Load(fileName);

            log.Runs[0].Invocations[0].ToolExecutionNotifications.Should().BeNull();
            log.Runs[0].Invocations[0].ToolConfigurationNotifications.Count(t => t.Message.Text.Contains("skipped")).Should().BeGreaterThanOrEqualTo(1);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnalyzeCommand_ReportsOversizedPEAndContinues(bool ignorePELoadError)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory();
            try
            {
                string normalPE = GetThisTestAssemblyFilePath();
                string oversizedPE = Path.Combine(directory.FullName, "oversized.exe");
                string output = Path.Combine(directory.FullName, "analysis.sarif");
                const long oversizedLength = (long)int.MaxValue + 1;
                File.Copy(normalPE, oversizedPE);
                using (FileStream stream = File.OpenWrite(oversizedPE))
                {
                    MarkFileSparse(stream);
                    stream.SetLength(oversizedLength);
                }

                var options = new AnalyzeOptions
                {
                    TargetFileSpecifiers = new[] { oversizedPE, normalPE },
                    OutputFilePath = output,
                    IgnorePELoadError = ignorePELoadError,
                    IgnorePdbLoadError = true,
                    Threads = 1,
                    Kind = new[] { ResultKind.Fail, ResultKind.Pass },
                };

                new MultithreadedAnalyzeCommand().Run(options).Should().Be(ignorePELoadError ? 0 : 1);
                Run run = SarifLog.Load(output).Runs.Single();
                Notification note = run.Invocations.Single().ToolConfigurationNotifications
                    .Single(notification => notification.Descriptor?.Id == "ERR998.PEImageTooLarge");
                note.Level.Should().Be(ignorePELoadError ? FailureLevel.Warning : FailureLevel.Error);
                note.Message.Text.Should().Contain(oversizedPE).And.Contain(oversizedLength.ToString());
                run.Results.Should().Contain(result => result.Locations.Any(location =>
                    location.PhysicalLocation.ArtifactLocation.Uri.GetFileName() == Path.GetFileName(normalPE)));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Theory]
        [InlineData("sha-256")]
        [InlineData("sha-1")]
        public void AnalyzeCommand_ComputeFileHashes_Works(string expectedHashAlgorithm)
        {
            if (!PlatformSpecificHelpers.RunningOnWindows()) { return; }

            string fileName = Path.Combine(Path.GetTempPath(), "AnalyzeCommand_ComputeFileHashes_Works.sarif");
            string pathDeterminismTest = Path.Combine(TestData, "PE", "Managed_x64_VS2022_CSharp_Net48_Default.exe");

#pragma warning disable CS0618 // Type or member is obsolete
#pragma warning disable CS0612 // Type or member is obsolete
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new string[] {
                    pathDeterminismTest
                },
                OutputFilePath = fileName,
                OutputFileOptions = new[] { FilePersistenceOptions.ForceOverwrite },
                ComputeFileHashes = true,
                Statistics = true,
            };
#pragma warning restore CS0612 // Type or member is obsolete
#pragma warning restore CS0618 // Type or member is obsolete

            var command = new MultithreadedAnalyzeCommand();

            command.Run(options);
            var log = SarifLog.Load(fileName);

            log.Runs[0].Artifacts[0].Hashes.Should().ContainKey(expectedHashAlgorithm);
            log.Runs[0].Artifacts[0].Hashes.Should().HaveCount(2);
        }

        [Fact]
        public void AnalyzeCommand_InsertHashesAndAnalysisTargets_EmitsBothHashes()
        {
            string fileName = Path.Combine(
                Path.GetDirectoryName(GetThisTestAssemblyFilePath()),
                "AnalyzeCommand_InsertHashesAndAnalysisTargets_EmitsBothHashes.sarif");
            string[] targetFilePaths =
            {
                Path.Combine(TestData, "PE", "Managed_x64_VS2022_CSharp_Net48_Default.exe"),
                Path.Combine(TestData, "PE", "Managed_x64_VS2022_CSharp_NetCore31_Default.dll"),
            };
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = targetFilePaths,
                OutputFilePath = fileName,
                OutputFileOptions = new[] { FilePersistenceOptions.ForceOverwrite },
                DataToInsert = new[] { OptionallyEmittedData.Hashes, OptionallyEmittedData.AnalysisTargets },
                Threads = 2,
            };
            var command = new MultithreadedAnalyzeCommand();

            try
            {
                command.Run(options).Should().Be(0);
                var log = SarifLog.Load(fileName);
                var analysisTargets = log.Runs[0].Artifacts
                    .Where(artifact => artifact.Roles.HasFlag(ArtifactRoles.AnalysisTarget))
                    .ToList();

                analysisTargets.Should().HaveCount(targetFilePaths.Length);
                analysisTargets.Select(artifact => artifact.Location.Uri.GetFilePath())
                    .Should().BeEquivalentTo(targetFilePaths);

                using (new AssertionScope())
                {
                    foreach (Artifact artifact in analysisTargets)
                    {
                        byte[] contents = File.ReadAllBytes(artifact.Location.Uri.GetFilePath());
                        var expectedHashes = new Dictionary<string, string>
                        {
                            ["sha-1"] = Convert.ToHexString(SHA1.HashData(contents)),
                            ["sha-256"] = Convert.ToHexString(SHA256.HashData(contents)),
                        };
                        artifact.Hashes.Should().BeEquivalentTo(expectedHashes);
                    }
                }
            }
            finally
            {
                File.Delete(fileName);
            }
        }

        [Fact]
        public void AnalyzeCommand_IncludeWixBinariesTest()
        {
            string fileName = Path.Combine(Path.GetTempPath(), "AnalyzeCommand_IncludeWixBinariesTest.sarif");
            string testPathV3 = Path.Combine(BaselineTestDataDirectory, "Wix_3.11.1_VS2017_Bootstrapper.exe");
            string testPathV4 = Path.Combine(TestData, "PE", "Wix_4.0.1_VS2022_Bundle.exe");
            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new string[] {
                    testPathV3
                },
                OutputFilePath = fileName,
                OutputFileOptions = new[] { FilePersistenceOptions.ForceOverwrite },
            };
            var command = new MultithreadedAnalyzeCommand();

            using (new AssertionScope())
            {
                var context = new BinaryAnalyzerContext();
                command.Run(options, ref context);
                var log = SarifLog.Load(fileName);
                log.Runs[0].Results.Should().HaveCount(0);

                context.IncludeWixBinaries = true;
                command.Run(options, ref context);
                log = SarifLog.Load(fileName);
                log.Runs[0].Results.Should().HaveCount(1);

                options.TargetFileSpecifiers = new string[] { testPathV4 };
                context = new BinaryAnalyzerContext
                {
                    IncludeWixBinaries = false
                };
                command.Run(options, ref context);
                log = SarifLog.Load(fileName);
                log.Runs[0].Results.Should().HaveCount(0);

                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    log.Runs[0].Invocations[0].ToolConfigurationNotifications.Should().BeNull();
                }
                else
                {
                    log.Runs[0].Invocations[0].ToolConfigurationNotifications.Should().HaveCountGreaterThan(1);
                    log.Runs[0].Invocations[0].ToolConfigurationNotifications.All(n => n.Descriptor.Id == "WRN998.UnsupportedPlatform");
                }

                context.IncludeWixBinaries = true;
                command.Run(options, ref context);
                log = SarifLog.Load(fileName);
                log.Runs[0].Results.Should().HaveCount(0);

                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    log.Runs[0].Invocations[0].ToolConfigurationNotifications.Should().HaveCount(1);
                    log.Runs[0].Invocations[0].ToolConfigurationNotifications.All(n => n.Descriptor.Id == "ERR997.ExceptionLoadingPdb");
                }
                else
                {
                    log.Runs[0].Invocations[0].ToolConfigurationNotifications.Should().HaveCountGreaterThan(1);
                    log.Runs[0].Invocations[0].ToolConfigurationNotifications.All(n => n.Descriptor.Id == "WRN998.UnsupportedPlatform");
                }
            }
        }

        [Theory]
        [InlineData("HelloWorld_Cpp_Preprocesor_BUILDING_DLL_x64.dll")]
        public void AnalyzeCommand_ShouldReturnZeroExitCode_WhenIgnoringPdbAndPELoadErrors(string testDllPath)
        {
            string testDllPathCombined = Path.Combine(TestData, "Error", testDllPath);
            string outputFilePath = Path.GetTempFileName();

            var options = new AnalyzeOptions
            {
                TargetFileSpecifiers = new[] { testDllPathCombined },
                OutputFilePath = outputFilePath,
                OutputFileOptions = new[] { FilePersistenceOptions.ForceOverwrite },
                IgnorePdbLoadError = true,
                IgnorePELoadError = true
            };

            var command = new MultithreadedAnalyzeCommand();
            int exitCode = command.Run(options);

            exitCode.Should().Be(0);
        }

        private static SarifLog ReadSarifLog(IFileSystem fileSystem, string outputFilePath, Sarif.SarifVersion readSarifVersion)
        {
            SarifLog sarifLog;
            if (readSarifVersion == Sarif.SarifVersion.Current)
            {
                sarifLog = SarifLog.Load(outputFilePath);
            }
            else
            {
                SarifLogVersionOne actualLog = CommandBase.ReadSarifFile<SarifLogVersionOne>(fileSystem,
                                                                                             outputFilePath,
                                                                                             SarifContractResolverVersionOne.Instance);
                var visitor = new SarifVersionOneToCurrentVisitor();
                visitor.VisitSarifLogVersionOne(actualLog);
                sarifLog = visitor.SarifLog;
            }

            return sarifLog;
        }

        private static string GetThisTestAssemblyFilePath()
        {
            string filePath = typeof(AnalyzeCommandTests).Assembly.Location;
            return filePath;
        }
    }
}
