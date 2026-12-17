# Compilar SexyIRC para la Mac App Store

`tools/publish-appstore.sh` arma una `SexyIRC.app` con sandbox (obligatorio en la tienda) y, firmada para distribución, el `.pkg` que se sube a App Store Connect. Los permisos están en `packaging/macos/SexyIRC.entitlements`.

## Qué crear en el portal de Apple (una vez)

En [developer.apple.com → Certificates, IDs & Profiles](https://developer.apple.com/account/resources):

1. **Identificador (App ID)** explícito `dev.sexyirc.app`, plataforma macOS. No hace falta marcar ninguna capacidad: el sandbox va en la firma.
2. **Certificado de la app**: *Apple Distribution* (o el antiguo *Mac App Distribution*, que aparece como "3rd Party Mac Developer Application").
3. **Certificado del instalador**: *Mac Installer Distribution* (aparece como "3rd Party Mac Developer Installer").
   Crea ambos con una solicitud de Acceso a Llaveros y haz doble clic en los `.cer` para meterlos en el llavero.
4. **Perfil de aprovisionamiento** tipo *Mac App Store Connect* para `dev.sexyirc.app` con el certificado del paso 2. Descarga el `.provisionprofile` (fuera del repo).
5. En [App Store Connect](https://appstoreconnect.apple.com): crea la app (macOS, bundle ID `dev.sexyirc.app`), y en *Usuarios y acceso → Integraciones* una **clave de API** (rol *Developer* o *App Manager*) si vas a subir desde la terminal. Guarda el `.p8` en `~/.appstoreconnect/private_keys/AuthKey_<id>.p8`.

Comprueba los nombres exactos de los certificados con `security find-identity -v`.

## Variables de entorno

Nunca se guardan en el repo.

| Variable | Valor |
|---|---|
| `APPSTORE_APP_IDENTITY` | `"Apple Distribution: <nombre> (<equipo>)"` |
| `APPSTORE_INSTALLER_IDENTITY` | `"3rd Party Mac Developer Installer: <nombre> (<equipo>)"` |
| `APPSTORE_PROFILE` | ruta al `.provisionprofile` |
| `APPSTORE_BUILD_NUMBER` | opcional: `CFBundleVersion`; tiene que subir en cada envío (por defecto, la versión del csproj) |
| `APPSTORE_MIN_MACOS` | opcional: macOS mínimo (por defecto 13.0) |
| `APPSTORE_API_KEY`, `APPSTORE_API_ISSUER` | id de la clave de API y el issuer id, solo para validar o subir |

## Comandos

```sh
export DOTNET_ROLL_FORWARD=Major   # solo si no tienes el runtime de .NET 10

# Prueba local: misma app y mismo sandbox, firma ad hoc, sin perfil ni .pkg
tools/publish-appstore.sh --dev
open -n binario/appstore-dev/SexyIRC.app

# Build de la tienda -> binario/appstore/SexyIRC-<versión>.pkg
tools/publish-appstore.sh

# Lo mismo y validar, o subir, con altool
tools/publish-appstore.sh --validate
tools/publish-appstore.sh --upload
```

En vez de `--upload` también puedes arrastrar el `.pkg` a la app **Transporter**.

La app con sandbox guarda todo en `~/Library/Containers/dev.sexyirc.app` (configuración, logs, scripts), aparte de la versión de GitHub. Para empezar de cero en las pruebas, borra esa carpeta con la app cerrada.

## Decisiones

- **Solo Apple Silicon (arm64).** El ejecutable es un single-file de .NET y no se puede unir con `lipo` en un binario universal. La tienda acepta apps solo arm64 que piden macOS 13 o posterior, así que `LSMinimumSystemVersion` es 13.0. Las librerías nativas (Skia, HarfBuzz, Avalonia) ya vienen universales.
- **Estructura del bundle**: `Contents/MacOS/sexyirc` (único Mach-O ahí), las `.dylib` en `Contents/Frameworks` (la app las carga desde ahí) y el icono y las licencias en `Contents/Resources`. El icono incluye 1024 px (512@2x), que la tienda exige.
- **Permisos**: sandbox, red cliente (IRC) y servidor (DCC escucha un puerto), archivos elegidos por el usuario (importar de Halloy) y Descargas (DCC guarda en `~/Downloads/SexyIRC`). Sin excepciones temporales ni `disable-library-validation`.
- **Sin procesos auxiliares en macOS**: las notificaciones usan el Centro de notificaciones (pide permiso la primera vez), y los enlaces y la carpeta de logs se abren con NSWorkspace.
- **Halloy**: con sandbox no se puede leer su carpeta; la paleta (Ctrl+K → importar redes de Halloy) abre un selector para elegir su `config.toml` (⌘⇧G y `~/Library/Application Support/halloy`).
- **`/dcc send`**: con sandbox solo puede leer archivos de `~/Downloads`.
- **Cifrado**: solo TLS estándar del sistema, por eso `ITSAppUsesNonExemptEncryption` es `false`.
