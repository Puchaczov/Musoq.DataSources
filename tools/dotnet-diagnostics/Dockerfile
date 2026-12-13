FROM mcr.microsoft.com/dotnet/sdk:10.0.400@sha256:e1ffd2a92ae84c1291bc1b6887501f8af98e6331e7af6d4c8d37168c5e87a64c AS sdk
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
FROM sdk AS build
RUN dotnet tool install dotnet-trace --tool-path /tools --version 9.0.661903 --allow-roll-forward && \
    dotnet tool install dotnet-dump --tool-path /tools --version 10.0.750501
WORKDIR /src
COPY Directory.Build.props Directory.Build.targets ./
COPY Musoq.DataSources.DotNetDiagnostics/*.csproj Musoq.DataSources.DotNetDiagnostics/*.props Musoq.DataSources.DotNetDiagnostics/
COPY Musoq.DataSources.Tests.Common/*.csproj Musoq.DataSources.Tests.Common/
COPY Musoq.DataSources.DotNetDiagnostics.Tests/*.csproj Musoq.DataSources.DotNetDiagnostics.Tests/
COPY Musoq.DataSources.DotNetDiagnostics.Benchmarks/*.csproj Musoq.DataSources.DotNetDiagnostics.Benchmarks/
COPY Musoq.DataSources.DotNetDiagnostics.CommandLineArguments/*.csproj Musoq.DataSources.DotNetDiagnostics.CommandLineArguments/
COPY Musoq.DataSources.DotNetDiagnostics.CommandLineArguments.Tests/*.csproj Musoq.DataSources.DotNetDiagnostics.CommandLineArguments.Tests/
RUN for project in Tests Benchmarks CommandLineArguments.Tests; do dotnet restore Musoq.DataSources.DotNetDiagnostics.$project -r linux-x64 || exit 1; done
COPY . .
RUN for project in Tests Benchmarks CommandLineArguments.Tests; do dotnet publish Musoq.DataSources.DotNetDiagnostics.$project --no-restore -c Release -r linux-x64 --no-self-contained -o /fixture/$project || exit 1; done

FROM sdk
COPY --from=build /tools /tools
COPY --from=build /fixture /fixture
COPY examples/dotnet/lab /recipes
COPY tools/dotnet-diagnostics/*.txt /
COPY tools/dotnet-diagnostics/run.sh /run.sh
RUN sed -i 's/\r$//' /run.sh /cases.txt /heaps.txt
USER app
WORKDIR /tmp
ENTRYPOINT ["/usr/bin/env", "-i", "PATH=/usr/bin:/bin:/usr/share/dotnet", "DOTNET_ROOT=/usr/share/dotnet", "DOTNET_CLI_TELEMETRY_OPTOUT=1", "DOTNET_NOLOGO=1", "HOME=/tmp", "LANG=C.UTF-8", "TZ=UTC", "MUSOQ_TEST_CAPTURE=/tmp", "timeout", "-k", "10", "1200", "sh", "/run.sh"]
