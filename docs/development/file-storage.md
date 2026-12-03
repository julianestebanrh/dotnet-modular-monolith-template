# File Storage

`IFileStorage` (in `Shared/Application/Ports`) stores bytes under opaque keys. It knows nothing about users, ownership, retention or business metadata: the module that owns a file decides who may read it, builds its keys, and decides when to delete it.

## Choosing a provider

Storage is optional. When `Storage:Provider` is absent nothing is registered and the application starts normally. When it is present the options are validated at startup (`ValidateOnStart`) and `IFileStorage` is a Singleton.

<!--#if (IncludePdf)-->
**With Files enabled (`--include-pdf`), storage is required:** startup fails without `Storage:Provider`. Files owns generated-file metadata and storage references; owners authorize downloads through `IFileAccess`, not raw storage keys. See [Files and PDF](files-and-pdf.md) for that workflow; the byte-only port remains independent.
<!--#endif-->

| `Storage:Provider` | Use for | Temporary URLs |
|---|---|---|
| `Local` | Development, single-node deployments with a persistent volume. | `null` |
| `S3Compatible` | AWS S3, MinIO, Cloudflare R2, SeaweedFS, any S3-compatible service. | Presigned GET URL |

```jsonc
{
  "Storage": {
    "Provider": "S3Compatible",          // or "Local"
    "KeyPrefix": "",                      // optional, e.g. "prod" to share one bucket between environments
    "MaxFileSizeBytes": 26214400,         // default 25 MB, must be > 0
    "Local": { "RootPath": "storage" },   // relative paths resolve against AppContext.BaseDirectory
    "S3": {
      "ServiceUrl": "http://localhost:8333",   // omit for AWS and set Region
      "Region": "us-east-1",
      "Bucket": "files",
      "AccessKey": "...",                 // supply through a secret store, never source control
      "SecretKey": "...",
      "ForcePathStyle": true,             // default true when ServiceUrl is set
      "AuthenticationRegion": "us-east-1"
    }
  }
}
```

Environment variables use the usual `Storage__S3__SecretKey` form.

`src/Api/appsettings.json` carries the defaults (`KeyPrefix`, `MaxFileSizeBytes`) but deliberately no `Provider`: a provider in the base file would switch storage on for every deployment. `AppSettingsDefaultsTests` keeps the file equal to the defaults compiled into the options classes.

## Rules for callers

- Inject `IFileStorage` only from the owning module's Infrastructure/Application code. Never reference `Amazon.*`, `LocalFileStorage` or `S3CompatibleFileStorage` from a module (`FileStorageBoundaryTests`); both providers are internal.
- A key is relative, forward-slash separated, at most 1024 UTF-8 bytes and contains no empty, `.` or `..` segments, backslashes, control characters or encoded traversal. Spaces, `+` and Unicode are fine. Build keys from identifiers you control (for example `documents/{ownerId}/{fileId}.bin`), never from user-supplied file names.
- `KeyPrefix` is applied inside the provider; callers never include it.
- `SaveAsync` replaces an existing object atomically and does not dispose your stream. Objects larger than `MaxFileSizeBytes` fail with `FileStorageException` before a complete object is published. Set the limit for your use case; S3 uploads are staged in memory, so a larger limit increases memory use per concurrent upload.
- `GetTemporaryUrlAsync` returns a bearer URL (at most seven days). Treat it like a credential: do not log it or put it in an email without the owning module's authorization decision. It returns `null` for `Local`.
- Failures surface as `FileStorageException` with a safe category; messages never include credentials, absolute paths or content.

## Providers

**Local.** Keys map to subdirectories under the root. The resolved path must stay under the root, symlinks and reparse points at or below the root are rejected, and writes go to a temporary file in the same directory before an atomic move. This is not an OS sandbox: the root and its ancestors must be controlled by the host. Use a dedicated root on a case-sensitive file system if keys differing only by case must stay distinct.

**S3-compatible.** Uses `AWSSDK.S3` with a Singleton client. For a custom `ServiceUrl` it uses path-style addressing, and the presigned URL protocol follows the endpoint scheme (the SDK would otherwise default to HTTPS even for an `http` endpoint). A missing object is not an error: `OpenReadAsync` returns `null`, `ExistsAsync` returns `false` and `DeleteAsync` is idempotent.

## Local development

`docker compose up -d` (and the Aspire `AppHost`) start SeaweedFS, an Apache-2.0 S3-compatible server, pinned by version and digest with a `/healthz` check. Its S3 API is at <http://localhost:8333>. The credentials in `docker/seaweedfs/s3.json` are public placeholders for development only; buckets are created on the first upload by that admin identity. The API does not use it until you configure `Storage:*`, for example:

```bash
export Storage__Provider=S3Compatible
export Storage__S3__ServiceUrl=http://localhost:8333
export Storage__S3__Bucket=files
export Storage__S3__AccessKey=local-dev-access
export Storage__S3__SecretKey=local-dev-secret-change-me
```

`docker-compose.full.yml` does not include it.

## Tests

- Unit: key validation, options validation (including "absent provider registers nothing"), traversal and symlink attempts, prefix handling, size limits for seekable and non-seekable streams, atomic writes, presigned URL protocol.
- Integration (`FileStorageContractTests`): one contract suite run against `Local` and against SeaweedFS in Testcontainers, covering round trips, overwrite, missing objects, idempotent delete, special-character keys, temporary URLs (fetchable, tampered, expired), invalid keys, size limits and prefix isolation. The container is started from the pinned digest; CI pre-pulls the image.
- Expiry is checked by waiting for the URL to stop working instead of a fixed delay, because the server validates it with its own clock and a container/VM clock can differ from the host's.

## Operations

- Provide `Storage:S3:AccessKey` and `SecretKey` from the secret store, grant the identity only the bucket it needs, and enable server-side encryption and versioning/lifecycle rules on the bucket according to your retention policy; this template does not manage them.
- Deleting data is the owning module's decision. This port performs no retention.
