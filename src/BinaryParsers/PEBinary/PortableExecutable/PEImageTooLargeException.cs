// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System;

namespace Microsoft.CodeAnalysis.BinaryParsers.PortableExecutable
{
    public sealed class PEImageTooLargeException : Exception
    {
        internal PEImageTooLargeException(string fileName, long sizeInBytes)
            : base($"Cannot analyze PE file '{fileName}': its size is {sizeInBytes} bytes, exceeding the PE reader limit of {int.MaxValue} bytes.")
        {
        }
    }
}
