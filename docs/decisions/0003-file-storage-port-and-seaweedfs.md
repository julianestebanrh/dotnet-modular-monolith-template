# Provide file storage behind a byte-only port with Local and S3-compatible providers

**Status:** Accepted

## Context

Generated projects need to store files (for example generated PDFs) without each one re-implementing storage, and without coupling modules to a vendor SDK. Constraints: module boundaries stay intact (`Shared` holds technical building blocks only, no business rules), storage must be selectable by configuration, and local development and CI need an S3-compatible server whose license and maintenance are acceptable. MinIO was rejected as the default because of its AGPL license and its changed image distribution policy. SeaweedFS (Apache-2.0, release 4.48) passed a time-boxed spike: put/get/head/delete, presigned GET, expiry and tamper rejection with `AWSSDK.S3`.

## Decision

- `IFileStorage` in `Shared/Application/Ports` handles bytes by opaque key only. Authorization, retention and business metadata stay with the owning module.
- Two internal providers in `Shared/Infrastructure`, always compiled in and selected by `Storage:Provider`: `Local` (path-traversal and symlink protection, atomic writes) and `S3Compatible` (`AWSSDK.S3`, path-style for custom endpoints). Absent configuration registers nothing.
- An optional `Storage:KeyPrefix` isolates environments, and `Storage:MaxFileSizeBytes` (default 25 MB) is enforced before a complete object is published.
- SeaweedFS is the development and test S3 server, pinned by version and digest, with a shared contract suite run against both providers. Production S3 endpoints are the adopting team's choice.
- Modules must not reference `Amazon.*` or the concrete providers (architecture test).

## Consequences

- Any module can store files without a vendor dependency, and the contract suite keeps the providers interchangeable.
- The S3 provider stages uploads in memory, so very large limits cost memory per concurrent upload; streaming multipart upload is a possible later change.
- Temporary URLs are bearer credentials; the owning module must authorize before issuing them.
- The digest-pinned image needs a deliberate bump, and the dev credentials in `docker/seaweedfs/s3.json` are public placeholders.
- Retention, encryption at rest and bucket policy are deployment concerns, documented but not managed here.

## Evidence

- [File storage guide](../development/file-storage.md)
- `IFileStorage`, `Shared/Infrastructure/Storage/`, `FileStorageContractTests`, `FileStorageBoundaryTests`
- Spike notes: SeaweedFS 4.48 against `AWSSDK.S3` 4.0.104.4
