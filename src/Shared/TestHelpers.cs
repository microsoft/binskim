// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

// CS0436: The type 'TestHelpers' in 'X' conflicts with the imported type
// 'TestHelpers' in 'Y'. Using the type defined in 'X'.
//
// This type is injected into all test assemblies and this warning therefore
// occurs when test assemblies reference each other. In that case, each test
// assembly will prefer its own copy, which is fine.
#pragma warning disable CS0436

global using static Microsoft.CodeAnalysis.BinSkim.TestHelpers;

using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

namespace Microsoft.CodeAnalysis.BinSkim
{
    internal static class TestHelpers
    {
        internal static void MarkFileSparse(FileStream stream)
        {
            if (OperatingSystem.IsWindows() &&
                !DeviceIoControl(stream.SafeFileHandle, 0x000900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint controlCode,
            IntPtr input, uint inputSize, IntPtr output, uint outputSize,
            out uint bytesReturned, IntPtr overlapped);

        internal static string DiaCandidatePath { get; private set; }

        [ModuleInitializer]
        internal static void ConfigureNativeDia()
        {
            string candidate = Environment.GetEnvironmentVariable("BINSKIM_DIA_CANDIDATE");
            if (string.IsNullOrEmpty(candidate))
            {
                return;
            }
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Native DIA validation requires Windows.");
            }

            DiaCandidatePath = Path.GetFullPath(candidate);
            if (!File.Exists(DiaCandidatePath))
            {
                throw new FileNotFoundException("The candidate DIA DLL does not exist.", DiaCandidatePath);
            }

            // Test assemblies can reference each other; register once before any DIA import binds.
            Assembly binaryParsers = typeof(BinaryParsers.PEBinary).Assembly;
            lock (binaryParsers)
            {
                const string registrationKey = "BinSkim.Test.DiaCandidatePath";
                if (AppContext.GetData(registrationKey) is string registered)
                {
                    if (!registered.Equals(DiaCandidatePath, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("Test assemblies configured different candidate DIA DLLs.");
                    }
                    return;
                }

                NativeLibrary.SetDllImportResolver(binaryParsers,
                    (name, assembly, searchPath) => name.Equals("msdia140.dll", StringComparison.OrdinalIgnoreCase)
                        ? NativeLibrary.Load(DiaCandidatePath)
                        : IntPtr.Zero);
                AppContext.SetData(registrationKey, DiaCandidatePath);
            }
        }

        internal static string TestData = GetTestDirectory("Test.UnitTests.BinaryParsers", "TestData");

        internal static string BaselineTestDataDirectory = GetTestDirectory("Test.FunctionalTests.BinSkim.Driver", "BaselineTestData");

        internal static string SourceLinkTestDataDirectory = GetTestDirectory("Test.FunctionalTests.BinSkim.Driver", "SourceLinkTestData");

        internal static string GetTestDirectory(params string[] relativeDirectories)
        {
            string relativeDirectory = Path.Combine(relativeDirectories);
            string codeBasePath = Assembly.GetExecutingAssembly().Location;
            string dirPath = Path.GetDirectoryName(codeBasePath);
            dirPath = Path.Combine(dirPath, "..", "..", "..", "..", "src");
            dirPath = Path.GetFullPath(dirPath);
            return Path.Combine(dirPath, relativeDirectory);
        }
    }
}
