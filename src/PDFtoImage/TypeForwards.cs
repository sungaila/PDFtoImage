#if !NETSTANDARD2_0
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

// Keep references compiled against the .NET Standard 2.0 polyfills valid when NuGet selects a newer asset.
#pragma warning disable RS0016, RS0041 // The forwarded members and their nullability are owned by the platform.
[assembly: TypeForwardedTo(typeof(Index))]
[assembly: TypeForwardedTo(typeof(Range))]
[assembly: TypeForwardedTo(typeof(DoesNotReturnAttribute))]
[assembly: TypeForwardedTo(typeof(NotNullWhenAttribute))]

#if NET5_0_OR_GREATER
[assembly: TypeForwardedTo(typeof(IsExternalInit))]
#endif
#pragma warning restore RS0016, RS0041
#endif