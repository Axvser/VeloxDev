# Unix test image.
# The product projects also target net11.0, so the build needs the .NET 11 SDK; the test projects
# target net10.0, so the container also carries the .NET 10 runtime and ASP.NET Core runtime.
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS rt10
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS asp10
FROM mcr.microsoft.com/dotnet/sdk:11.0

COPY --from=rt10 /usr/share/dotnet/shared/Microsoft.NETCore.App/ /usr/share/dotnet/shared/Microsoft.NETCore.App/
COPY --from=rt10 /usr/share/dotnet/host/fxr/ /usr/share/dotnet/host/fxr/
COPY --from=asp10 /usr/share/dotnet/shared/Microsoft.AspNetCore.App/ /usr/share/dotnet/shared/Microsoft.AspNetCore.App/
