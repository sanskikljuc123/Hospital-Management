# Build context is the backend/ folder:  docker build -f api/Dockerfile .
# Base images pinned to a digest (R-040); Dependabot updates tag and digest together.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src

# Restore first so the package layer is cached until a project file changes.
COPY Domain/Domain.csproj Domain/
COPY Data/Data.csproj Data/
COPY Services/Services.csproj Services/
COPY HospitalManagement.ServiceDefaults/HospitalManagement.ServiceDefaults.csproj HospitalManagement.ServiceDefaults/
COPY api/api.csproj api/
RUN dotnet restore api/api.csproj

COPY Domain/ Domain/
COPY Data/ Data/
COPY Services/ Services/
COPY HospitalManagement.ServiceDefaults/ HospitalManagement.ServiceDefaults/
COPY api/ api/
RUN dotnet publish api/api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS final
WORKDIR /app
COPY --from=build /app/publish .
# Non-root user provided by the base image.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "api.dll"]
