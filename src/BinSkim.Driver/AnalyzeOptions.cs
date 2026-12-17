// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;

using CommandLine;

using Microsoft.CodeAnalysis.Sarif.Driver;

namespace Microsoft.CodeAnalysis.IL
{
    [Verb("analyze", HelpText = "Analyze one or more binary files for security and correctness issues.")]
    public class AnalyzeOptions : AnalyzeOptionsBase
    {
        private IEnumerable<string> trace = Array.Empty<string>();
        [Option(
            "trace",
            Separator = ';',
            Default = new string[] { },
            HelpText = "Execution traces, expressed as a semicolon-delimited list enclosed in double quotes, " +
                       "that should be emitted to the console and log file (if appropriate). " +
                       "Valid values: PdbLoad, ScanTime, RuleScanTime, PeakWorkingSet, TargetsScanned, ResultsSummary.")]
        public new IEnumerable<string> Trace
        {
            get => this.trace;
            set
            {
                this.trace = value;
                base.Trace = value?.Where(s => s != nameof(IL.Traces.PdbLoad));
            }
        }

        [Option(
            "sympath",
            HelpText = "Symbols path value, e.g., Cache*c:\\symbols;SRV*https://msdl.microsoft.com/download/symbols " +
                       "or Cache*d:\\symbols;Srv*https://symweb. See " +
                       "https://docs.microsoft.com/en-us/windows-hardware/drivers/debugger/advanced-symsrv-use for " +
                       "syntax information. Note that BinSkim will clear the _NT_SYMBOL_PATH and _NT_ALT_SYMBOL_PATH " +
                       "environment variables at runtime. Use this argument instead for specifying the symbol path." +
                       "WARNING: Be sure to specify a local file cache in the symbol path if at all possible, in order " +
                       "to avoid the possibility of significance time-to-analyze performance degradataion.")]
        public string SymbolsPath { get; internal set; }

        [Option(
            "local-symbol-directories",
            HelpText = "A set of semicolon-delimited local directory paths that will be examined when attempting to locate PDBs.")]
        public string LocalSymbolDirectories { get; internal set; }

        [Option(
            "dwarf-string-read-threshold",
            HelpText = "Use file-backed reads for DWARF string sections whose size is at least this many bytes. " +
                       "By default, DWARF string sections are loaded into memory.")]
        public ulong? DwarfStringSectionFileReadThreshold { get; set; }

        [Option(
            "ignorePdbLoadError",
            HelpText = "If enabled, BinSkim won't break if we have a 'PdbLoadingException'.")]
        public bool? IgnorePdbLoadError { get; set; }

        [Option(
            "ignorePELoadErrors",
            HelpText = "If enabled, oversized PE files and PE rule applicability errors do not cause a failure exit code.")]
        public bool? IgnorePELoadError { get; set; }

        [Option(
            "ignoreBinaryAnalysisErrors",
            HelpText = "If enabled, BinSkim will not disable a rule or return a failure exit code when "
                     + "the rule throws an exception on a specific target (e.g. a corrupt or tampered "
                     + "binary). The rule remains active for subsequent targets.")]
        public bool? IgnoreBinaryAnalysisErrors { get; set; }

        [Option(
            "disable-telemetry",
            HelpText = "If enabled, BinSkim will disable telemetry.")]
        public bool? DisableTelemetry { get; set; }

        [Option(
            "disable-archive-extraction",
            HelpText = "If enabled, BinSkim will not extract and scan files inside archive formats " +
                       "(ZIP, OPC packages, etc.). By default, the SARIF driver recursively extracts " +
                       "archives up to a depth of 10.")]
        public bool? DisableArchiveExtraction { get; set; }

        [Option(
            "enable-disabled-rules",
            Separator = ';',
            HelpText = "Rules to enable that are otherwise disabled by default, expressed as a semicolon-delimited " +
                       "list enclosed in double quotes. Each entry is RuleId or RuleId:Level where Level is " +
                       "Error, Warning, or Note. If Level is omitted, the rule's default level is used. " +
                       "Example: \"BA2032:Note;BA2029\"")]
        public IEnumerable<string> EnableRules { get; set; } = Array.Empty<string>();

        [Option(
            "run-only-rules",
            Separator = ';',
            HelpText = "Disable all rules and enable only those specified, expressed as a semicolon-delimited " +
                       "list enclosed in double quotes. Each entry is RuleId or RuleId:Level where Level is " +
                       "Error, Warning, or Note. If Level is omitted, the rule's default level is used. " +
                       "Example: \"BA4001;BA2032:Note\"")]
        public IEnumerable<string> RunOnlyRules { get; set; } = Array.Empty<string>();

        [Option(
            's',
            "statistics",
            HelpText = "Generate timing and other statistics for analysis session.")]
        [Obsolete()]
        public bool Statistics { get; set; }

        [Option(
            'h',
            "hashes",
            HelpText = "Output SHA1, and SHA-256 hash of analysis targets when emitting SARIF reports.")]
        [Obsolete("Use --insert instead, passing 'Hashes' along with any other references to data to be inserted.")]
        public bool ComputeFileHashes { get; set; }


        // Hidden option for test normalization purposes.
        [Option("enlistment-root",
                HelpText = "BinSkim enlistment root. Used for normalizing test outputs.",
                Hidden = true)]
        public string EnlistmentRoot { get; set; }
    }
}
