// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Composition;
using System.Linq;

using ELFSharp.ELF;
using ELFSharp.ELF.Sections;
using ELFSharp.ELF.Segments;

using Microsoft.CodeAnalysis.BinaryParsers;
using Microsoft.CodeAnalysis.BinaryParsers.Dwarf;
using Microsoft.CodeAnalysis.IL.Sdk;
using Microsoft.CodeAnalysis.Sarif;
using Microsoft.CodeAnalysis.Sarif.Driver;

using static Microsoft.CodeAnalysis.BinaryParsers.CommandLineHelper;


namespace Microsoft.CodeAnalysis.IL.Rules
{
    [Export(typeof(Skimmer<BinaryAnalyzerContext>)), Export(typeof(ReportingDescriptor))]
    public class EnableStackProtector : DwarfSkimmerBase
    {
        /// <summary>
        /// BA3003
        /// </summary>
        public override string Id => RuleIds.EnableStackProtector;

        public override MultiformatMessageString ShortDescription => new MultiformatMessageString
        {
            Text = RuleResources.BA3003_Title
        };

        /// <summary>
        /// The stack protector ensures that all functions that use buffers over a certain size will
        /// use a stack cookie(and check it) to prevent stack based buffer overflows, exiting if stack
        /// smashing is detected.Use '--fstack-protector-strong' (all buffers of 4 bytes or more) or
        /// '--fstack-protector-all' (all functions) to enable this.
        /// </summary>
        public override MultiformatMessageString FullDescription =>
            new MultiformatMessageString { Text = RuleResources.BA3003_EnableStackProtector_Description };

        protected override ICollection<string> MessageResourceNames => new string[] {
            nameof(RuleResources.BA3003_Pass),
            nameof(RuleResources.BA3003_Error),
            nameof(RuleResources.NotApplicable_InvalidMetadata)
        };

        public override AnalysisApplicability CanAnalyzeDwarf(IDwarfBinary target, Sarif.PropertiesDictionary policy, out string reasonForNotAnalyzing)
        {
            CanAnalyzeDwarfResult result = default;

            if (target is ElfBinary)
            {
                // Set result.Result to AnalysisApplicability.ApplicableToSpecifiedTarget for any case.
                // we have a fallback ELF symbol check in case DWARF compile args aren't present.
                result.Result = AnalysisApplicability.ApplicableToSpecifiedTarget;
            }
            else if (target is MachOBinary mainMacho)
            {
                foreach (SingleMachOBinary subMachO in mainMacho.MachOs)
                {
                    result = this.VerifyDwarfBinary(subMachO);
                    if (result.Result == AnalysisApplicability.ApplicableToSpecifiedTarget)
                    {
                        // if any machO is applicable
                        break;
                    }
                }
            }

            reasonForNotAnalyzing = result.Reason;
            return result.Result;
        }

        private static bool AnalyzeDwarf(IDwarfBinary binary, List<DwarfCompileCommandLineInfo> cliInfos, out List<DwarfCompileCommandLineInfo> failedList)
        {
            failedList = new List<DwarfCompileCommandLineInfo>();

            if (cliInfos == null)
            {
                cliInfos = binary.CommandLineInfos;
            }

            foreach (DwarfCompileCommandLineInfo info in cliInfos)
            {
                if (ElfUtility.GetDwarfCommandLineType(info.CommandLine) != DwarfCommandLineType.Gcc)
                {
                    continue;
                }

                bool failed = false;
                if ((!info.CommandLine.Contains("-fstack-protector-all", StringComparison.OrdinalIgnoreCase)
                    && !info.CommandLine.Contains("-fstack-protector-strong", StringComparison.OrdinalIgnoreCase))
                    || info.CommandLine.Contains("-fno-stack-protector", StringComparison.OrdinalIgnoreCase))
                {
                    failed = true;
                }
                else
                {
                    string[] paramToCheck = { "--param=ssp-buffer-size=" };
                    string paramValue = string.Empty;
                    bool found = GetOptionValue(info.CommandLine, paramToCheck, OrderOfPrecedence.FirstWins, ref paramValue);

                    if (found && !string.IsNullOrWhiteSpace(paramValue))
                    {
                        if (int.TryParse(paramValue, out int bufferSize))
                        {
                            if (bufferSize > 4)
                            {
                                failed = true;
                            }
                        }
                    }
                }

                if (failed)
                {
                    failedList.Add(info);
                }
            }

            return !failedList.Any();
        }

        private static bool AnalyzeSymbols(ElfBinary binary)
        {
            foreach (ISection section in binary.ELF.Sections)
            {
                if (section.Type == SectionType.DynamicSymbolTable || section.Type == SectionType.SymbolTable)
                {
                    var symbols = section as SymbolTable<ulong>;
                    if (symbols != null)
                    {
                        foreach (SymbolEntry<ulong> symbol in symbols.Entries)
                        {
                            if (symbol.Name == "__stack_chk_fail" || symbol.Name == "__stack_chk_guard" || symbol.Name == "__intel_security_cookie")
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            return false;
        }

        public override void Analyze(BinaryAnalyzerContext context)
        {
            IDwarfBinary binary = context.DwarfBinary();
            List<DwarfCompileCommandLineInfo> failedList;

            if (binary is ElfBinary elf)
            {
                var validGccCommandLineInfos = new List<DwarfCompileCommandLineInfo>();

                // Some real-world ELF binaries contain DWARF producer entries that
                // the DWARF parser does not yet understand (for example, newer
                // DW_FORM_* values emitted by recent toolchains, or string-form
                // references whose backing section the parser can't resolve).
                // In those cases binary.CommandLineInfos throws, which currently
                // aborts BA3003 entirely for the target via ERR998. Treat such
                // failures as "no DWARF compile-unit information available" so
                // the rule can fall back to the symbol-table heuristic below.
                //
                // The DWARF parser code paths reachable from CommandLineInfos
                // can throw any of InvalidOperationException, NotImplementedException,
                // ArgumentException, DwarfBufferOverreadException, and bare
                // System.Exception (see DwarfCompilationUnit / DwarfMemoryReader /
                // DwarfCommonInformationEntry). Because some call sites throw the
                // base Exception type directly, we cannot narrow this catch any
                // further without re-introducing the ERR998 abort for inputs the
                // parser doesn't yet recognise.
                List<DwarfCompileCommandLineInfo> commandLineInfos;
                try
                {
                    commandLineInfos = binary.CommandLineInfos;
                }
#pragma warning disable CA1031 // Do not catch general exception types -- intentional, see comment above.
                catch (Exception)
#pragma warning restore CA1031
                {
                    commandLineInfos = new List<DwarfCompileCommandLineInfo>();
                }

                foreach (DwarfCompileCommandLineInfo info in commandLineInfos)
                {
                    if (ElfUtility.GetDwarfCommandLineType(info.CommandLine) != DwarfCommandLineType.Gcc)
                    {
                        continue;
                    }
                    validGccCommandLineInfos.Add(info);
                }
                if (validGccCommandLineInfos.Count > 0)
                {
                    // Check using DWARF info
                    if (!AnalyzeDwarf(elf, validGccCommandLineInfos, out failedList))
                    {
                        // The stack protector was not found in '{0}'.
                        // This may be because '--stack-protector-strong' was not used,
                        // or because it was explicitly disabled by '-fno-stack-protectors'.
                        // Modules did not meet the criteria: {1}
                        context.Logger.Log(this,
                            RuleUtilities.BuildResult(FailureLevel.Error, context, null,
                                nameof(RuleResources.BA3003_Error),
                                context.CurrentTarget.Uri.GetFileName(),
                                DwarfUtility.GetDistinctNames(failedList, context.CurrentTarget.Uri.GetFileName())));
                        return;
                    }
                }
                else
                {
                    // Check using presence of stack check symbols
                    // this method is less accurate than the DWARF check,
                    // so it is only used as a fallback
                    if (!AnalyzeSymbols(elf))
                    {
                        context.Logger.Log(this,
                            RuleUtilities.BuildResult(FailureLevel.Error, context, null,
                                nameof(RuleResources.BA3003_Error),
                                context.CurrentTarget.Uri.GetFileName(),
                                context.CurrentTarget.Uri.GetFileName()));
                        return;
                    }

                }

                // Stack protector was found on '{0}'.
                context.Logger.Log(this,
                    RuleUtilities.BuildResult(ResultKind.Pass, context, null,
                        nameof(RuleResources.BA3003_Pass),
                        context.CurrentTarget.Uri.GetFileName()));
                return;
            }

            if (binary is MachOBinary mainBinary)
            {
                foreach (SingleMachOBinary subBinary in mainBinary.MachOs)
                {
                    if (!AnalyzeDwarf(subBinary, null, out failedList))
                    {
                        // The stack protector was not found in '{0}'.
                        // This may be because '--stack-protector-strong' was not used,
                        // or because it was explicitly disabled by '-fno-stack-protectors'.
                        // Modules did not meet the criteria: {1}
                        context.Logger.Log(this,
                            RuleUtilities.BuildResult(FailureLevel.Error, context, null,
                                nameof(RuleResources.BA3003_Error),
                                context.CurrentTarget.Uri.GetFileName(),
                                DwarfUtility.GetDistinctNames(failedList, context.CurrentTarget.Uri.GetFileName())));
                        return;
                    }
                }

                // Stack protector was found on '{0}'.
                context.Logger.Log(this,
                    RuleUtilities.BuildResult(ResultKind.Pass, context, null,
                        nameof(RuleResources.BA3003_Pass),
                        context.CurrentTarget.Uri.GetFileName()));
            }
        }

        private CanAnalyzeDwarfResult VerifyDwarfBinary(IDwarfBinary binary)
        {
            // We check for "any usage of non-gcc" as a default/standard compilation with clang leads to [GCC, Clang]
            // either because it links with a gcc-compiled object (cstdlib) or the linker also reading as GCC.
            // This has a potential for a False Negative if teams are using GCC and other tools.
            if (binary.Compilers.Any(c => c.Compiler != ElfCompilerType.GCC))
            {
                return new CanAnalyzeDwarfResult
                {
                    Reason = MetadataConditions.ElfNotBuiltWithGcc,
                    Result = AnalysisApplicability.NotApplicableToSpecifiedTarget
                };
            }
            else if (binary.Compilers.Any(c => c.Version.Major < 8))
            {
                return new CanAnalyzeDwarfResult
                {
                    Reason = MetadataConditions.ElfNotBuiltWithGccV8OrLater,
                    Result = AnalysisApplicability.NotApplicableToSpecifiedTarget
                };
            }
            else if (!binary.CommandLineInfos.Any(
                info => ElfUtility.GetDwarfCommandLineType(info.CommandLine) == DwarfCommandLineType.Gcc))
            {
                return new CanAnalyzeDwarfResult
                {
                    Reason = MetadataConditions.ElfNotBuiltWithDwarfDebugging,
                    Result = AnalysisApplicability.NotApplicableToSpecifiedTarget
                };
            }

            return new CanAnalyzeDwarfResult
            {
                Reason = null,
                Result = AnalysisApplicability.ApplicableToSpecifiedTarget
            };
        }
    }
}
