using System;
#if !NETSTANDARD2_0
using System.Diagnostics.CodeAnalysis;
#endif
using System.Runtime.CompilerServices;

// Older consumers reference these types in PDFtoImage, including the .NET Framework builds of 6.0.0.
#pragma warning disable RS0016, RS0041 // The forwarded members and their nullability are owned by the platform.
[assembly: TypeForwardedTo(typeof(Index))]
[assembly: TypeForwardedTo(typeof(Range))]

#if !NETSTANDARD2_0
[assembly: TypeForwardedTo(typeof(DoesNotReturnAttribute))]
[assembly: TypeForwardedTo(typeof(NotNullWhenAttribute))]
#endif

#if NET5_0_OR_GREATER
[assembly: TypeForwardedTo(typeof(IsExternalInit))]
#endif
#pragma warning restore RS0016, RS0041