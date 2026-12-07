# One build, two images: the verifier and the control room (which hosts the line). Build either with --target.
#
# Neither image contains the data it works on. The verifier gets instruments/ as a read-only volume at run time; the
# control room gets factory/ (work orders and prompts). The line never sees the instruments at all.

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore first, from project files only, so package downloads are cached until a project file changes.
COPY global.json Directory.Build.props Directory.Packages.props BankingDarkFactories.slnx ./
COPY src/Factory.Profiles/Factory.Profiles.csproj src/Factory.Profiles/
COPY src/Factory.Line/Factory.Line.csproj src/Factory.Line/
COPY src/Factory.Verifier/Factory.Verifier.csproj src/Factory.Verifier/
COPY src/Factory.ControlRoom/Factory.ControlRoom.csproj src/Factory.ControlRoom/
RUN dotnet restore src/Factory.Verifier/Factory.Verifier.csproj \
 && dotnet restore src/Factory.ControlRoom/Factory.ControlRoom.csproj

COPY src/ src/
RUN dotnet publish src/Factory.Verifier/Factory.Verifier.csproj -c Release --no-restore -o /out/verifier \
 && dotnet publish src/Factory.ControlRoom/Factory.ControlRoom.csproj -c Release --no-restore -o /out/control-room

# The verifier: the verifier team's A2A agent.
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS verifier
WORKDIR /app
COPY --from=build /out/verifier .
# A mount point owned by the non-root app user: Docker initialises an empty named volume with this ownership.
RUN mkdir -p /data && chown $APP_UID /data
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Factory.Verifier.dll"]

# The control room: the Blazor app that runs the line.
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS control-room
WORKDIR /app
COPY --from=build /out/control-room .
RUN mkdir -p /data && chown $APP_UID /data
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Factory.ControlRoom.dll"]
