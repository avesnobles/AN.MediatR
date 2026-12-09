# Build, Tests y Publicación

Este capítulo documenta el pipeline de build, los proyectos de test y el flujo de publicación a NuGet de AN.MediatR.

---

## Build.ps1

Fuente: [Build.ps1](../../Build.ps1).

```powershell
# Tomado de psake
function Exec { ... }  # helper que lanza excepción cuando $lastexitcode != 0

$repositoryRoot = $PSScriptRoot
$artifacts = Join-Path $repositoryRoot "artifacts"
$solution = Join-Path $repositoryRoot "AN.MediatR.sln"

exec { & dotnet clean $solution -c Release }
exec { & dotnet build $solution -c Release }
exec { & dotnet test  $solution -c Release --no-build -l trx --verbosity=normal }
exec { & dotnet pack  .\src\AN.MediatR\AN.MediatR.csproj -c Release -o $artifacts --no-build }
exec { & dotnet pack  .\src\AN.MediatR.Contracts\AN.MediatR.Contracts.csproj -c Release -o $artifacts --no-build }
exec { & dotnet pack  .\src\AN.MediatR.Extensions.Autofac.DependencyInjection\AN.MediatR.Extensions.Autofac.DependencyInjection.csproj -c Release -o $artifacts --no-build }
```

Lo que hace:

1. Limpia la carpeta `artifacts/`.
2. `dotnet clean -c Release` — limpia bin/obj.
3. `dotnet build -c Release` — restaura y compila todo.
4. `dotnet test -c Release --no-build -l trx` — ejecuta todos los tests, produciendo TRX para integración CI.
5. `dotnet pack` — empaqueta `AN.MediatR`, `AN.MediatR.Contracts` y `AN.MediatR.Extensions.Autofac.DependencyInjection`.

Salida: los tres paquetes `AN.*.<version>.nupkg` y sus paquetes de símbolos `.snupkg` en `artifacts/`.

> Nota: `Build.ps1` empaqueta los tres paquetes `AN.*`. `BuildContracts.ps1` se mantiene como utilidad para empaquetar solo el paquete de contratos por separado.

---

## BuildContracts.ps1

Build y pack del paquete de contratos por separado. Forma típica:

```powershell
dotnet clean ./src/AN.MediatR.Contracts/AN.MediatR.Contracts.csproj -c Release
dotnet build ./src/AN.MediatR.Contracts/AN.MediatR.Contracts.csproj -c Release -p:ContinuousIntegrationBuild=true
dotnet pack  ./src/AN.MediatR.Contracts/AN.MediatR.Contracts.csproj -c Release -o ./artifacts
```

- `ContinuousIntegrationBuild=true` habilita builds deterministas — importante para que `Microsoft.SourceLink.GitHub` embeba metadatos de commit reproducibles.
- `BuildContracts.ps1` puede empaquetar contratos por separado, pero su versión también la calcula MinVer a partir del tag Git.

---

## Push.ps1

Sube cada `.nupkg` de `./artifacts` al feed NuGet especificado por variables de entorno:

```powershell
if ($env:NUGET_API_KEY) {
    Get-ChildItem ./artifacts -Filter "*.nupkg" | ForEach-Object {
        dotnet nuget push $_.FullName --source $env:NUGET_URL --api-key $env:NUGET_API_KEY --skip-duplicate
    }
}
```

- `--skip-duplicate` es idempotente.
- Variables de entorno: `NUGET_URL` y `NUGET_API_KEY`. Ponlas como secrets del CI.

---

## Versionado con MinVer
Los tres proyectos de paquete usan MinVer para calcular su versión a partir de tags git:

- El último tag que casa `v*` (p. ej. `v12.5.0`) es la versión base.
- Si el commit actual está **taggeado**, la versión es exactamente el tag.
- Si no, MinVer añade una etiqueta pre-release y altura (`v12.5.1-alpha.0.3`).
- Builds de CI sin tags quedan como `0.0.0-alpha.0.<altura>` por defecto.

Para cortar una release:

1. Commit en tu rama de release.
2. `git tag v12.5.0`.
3. `git push origin <rama> --tags`.
4. El workflow `Release` compila, prueba y empaqueta el tag y deja los paquetes como artefactos del workflow. No los publica: la publicación es un paso manual (ver [CI/CD](#cicd)).

> AN.MediatR arranca su numeración desde el punto de fork v12.5. Los futuros números de versión dependerán de la política SemVer que adopte el equipo AN.

---

## Determinismo y source linking

`Directory.Build.props` pone `<Deterministic>true</Deterministic>` y cada csproj pone `<ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>` bajo GitHub Actions. Combinado con `Microsoft.SourceLink.GitHub`, produce binarios reproducibles.

---

## Resumen de tests

### `test/AN.MediatR.Tests`

Suite xUnit completa. Cubre:

- Dispatch request/response (genérico, void, dinámico).
- Publicación de notificaciones (secuencial y paralela, publishers custom).
- Composición de pipeline behaviors (orden, propagación de cancelación, cortocircuito).
- Procesadores pre y post.
- Handlers y actions de excepciones (orden de prioridad, `ApplyForUnhandledExceptions` vs. `ApplyForAllExceptions`).
- Dispatch de stream requests y composición de stream pipeline behaviors.
- Casos extremos de `HandlersOrderer` / `ObjectDetails`.
- Semántica de `Unit.Value`, `Unit.Task`, comparación y equality.
- Registro y escaneo DI (dentro de `test/AN.MediatR.Tests/MicrosoftExtensionsDI/`): escaneo, filtro `TypeEvaluator`, `AutoRegisterRequestProcessors`, límites de registro, idempotencia ante duplicados, accesibilidad.

> En v12.5 no hay proyecto separado `MediatR.DependencyInjectionTests` — todo vive en `MediatR.Tests`.

### `test/AN.MediatR.Benchmarks`

Microbenchmarks con `BenchmarkDotNet`:

- Latencia de `IMediator.Send` (frío vs. caliente).
- Latencia de `IMediator.Publish` (1 vs. N handlers).
- Coste de arranque de `CreateStream`.
- Overhead de pipeline behaviors por paso.
- Dispatch dinámico vs. tipado.

Ejecuta con:

```bash
dotnet run -c Release --project test/AN.MediatR.Benchmarks
```

---

## Firma de ensamblados

Ambos proyectos están **strong-named** con `AN.MediatR.snk`:

```xml
<SignAssembly>true</SignAssembly>
<AssemblyOriginatorKeyFile>..\..\AN.MediatR.snk</AssemblyOriginatorKeyFile>
```

En v12.5 **no hay `InternalsVisibleTo`** en `AN.MediatR.csproj` — el proyecto de tests no necesita acceso a tipos internos.

---

## CI/CD

Los workflows de GitHub Actions están en `.github/workflows/`:

| Workflow | Cuándo se ejecuta | Qué hace |
|----------|-------------------|----------|
| `ci.yml` | Push a `dev` o `main`, cualquier pull request, ejecución manual | Ejecuta `Build.ps1` (build, tests, pack) y sube como artefactos del workflow los resultados `.trx` y los paquetes. Nunca publica paquetes. |
| `release.yml` | Tags `vMAJOR.MINOR.PATCH`, con sufijo de prerelease opcional | Ejecuta el mismo build sobre el commit del tag, comprueba que cada paquete lleva la versión del tag y tiene su `.snupkg`, y sube los paquetes como artefactos del workflow. No publica en ningún feed. |
| `devskim.yml` | Push y pull requests a `dev` o `main`, semanal | Ejecuta el linter de seguridad DevSkim y envía los resultados a las alertas de code scanning del repositorio. |

- **Runner:** `ci.yml` y `release.yml` se ejecutan en `windows-latest`. Es el único runner que compila el target `net462`, que solo se añade cuando `IsWindows` es verdadero, así que es el único que construye el mismo paquete que se publica.
- **SDK:** los dos workflows instalan los SDK de .NET 8, 9 y 10. Esa lista debe seguir a los `TargetFrameworks` de `AN.MediatR.csproj` y `AN.MediatR.Tests.csproj`.
- **Permisos y secretos:** los dos workflows se ejecutan con `contents: read` y no usan ningún secreto.
- **Publicación:** se hace a mano con `Publish.ps1` / `devserver-publish.ps1`, como describe [20 - Workflow de publicación NuGet](20%20-%20Workflow_de_publicacion_NuGet.md). La publicación automática desde `release.yml` está pendiente de decidir el feed y su secreto.

`Build.ps1` ejecuta el mismo pipeline en local. Ningún workflow llama a `Push.ps1`; sigue disponible para un push manual.

Variables de entorno usadas por `Push.ps1`:

| Variable | Propósito |
|----------|-----------|
| `NUGET_URL` | Endpoint del feed NuGet |
| `NUGET_API_KEY` | API key para empujar paquetes |
| `GITHUB_ACTIONS` | Auto-definida por CI; activa `<ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>` |

---

## Matriz de frameworks destino

`AN.MediatR` produce binarios para varios TFMs:

| TFM | Notas |
|-----|-------|
| `netstandard2.0` | Compatibilidad más amplia. Depende de `Microsoft.Bcl.AsyncInterfaces` para `IAsyncEnumerable`. |
| `net10.0` | LTS actual. |
| `net11.0` | STS actual. |
| `net462` | .NET Framework 4.6.2, solo producido en builds Windows (condicional en `AN.MediatR.csproj`). |

Los builds `net8.0` y `net9.0` se retiraron cuando ambos runtimes salieron de soporte (noviembre de 2026). Las apps que sigan en .NET 8 o .NET 9 pueden instalar el paquete y reciben el build `netstandard2.0`, con la misma API pública.

`AN.MediatR.Contracts` apunta solo a `netstandard2.0`.

### Polyfills

- `IsExternalInit` (solo-dev): habilita accesores C# `init` en `netstandard2.0`.
- `Microsoft.Bcl.AsyncInterfaces` (solo `netstandard2.0`): aporta `IAsyncEnumerable<T>` e `IAsyncDisposable`.

---

## Warnings como errores

`Directory.Build.props`:

```xml
<PropertyGroup>
  <IsMac>$([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform($([System.Runtime.InteropServices.OSPlatform]::get_OSX())))</IsMac>
  <IsWindows>$([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform($([System.Runtime.InteropServices.OSPlatform]::get_Windows())))</IsWindows>

  <LangVersion>13.0</LangVersion>
  <NoWarn>$(NoWarn);CS1701;CS1702;CS1591;NU1900</NoWarn>
  <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
</PropertyGroup>
```

- `TreatWarningsAsErrors` mantiene el código limpio.
- `CS1591` (falta docstring XML) se suprime porque solo se documentan tipos públicos selectivamente.
- `CS1701` / `CS1702` son warnings de redirección de binding.

---

## Reproducir una release local

```powershell
# 1. Limpiar todo
dotnet clean -c Release

# 2. Build + test
dotnet build -c Release
dotnet test -c Release --no-build -l trx --verbosity=normal

# 3. Empaquetar los tres paquetes
dotnet pack ./src/AN.MediatR/AN.MediatR.csproj -c Release -o ./artifacts --no-build
dotnet pack ./src/AN.MediatR.Contracts/AN.MediatR.Contracts.csproj -c Release -o ./artifacts -p:ContinuousIntegrationBuild=true
dotnet pack ./src/AN.MediatR.Extensions.Autofac.DependencyInjection/AN.MediatR.Extensions.Autofac.DependencyInjection.csproj -c Release -o ./artifacts --no-build

# 4. (Opcional) Push
$env:NUGET_URL = "https://api.nuget.org/v3/index.json"
$env:NUGET_API_KEY = "<key>"
./Push.ps1
```

O simplemente:

```powershell
./Build.ps1
./BuildContracts.ps1
./Push.ps1
```
