# 0013 Dependencies

Status: accepted

- Runtime: `Npgsql` 11.0.0 and `Dapper` 2.1.100, versions in `Directory.Packages.props` only. The bridge needs no package for signatures or OpenAPI (0017). Nothing else beyond the ASP.NET Core shared framework, and no CSS or JavaScript library.
- Tests: `xunit.v3`, and `vitest`, `vite`, `@vitest/coverage-v8` with exact versions.
- Dependabot opens weekly grouped updates for NuGet, npm and Actions. Its `docker` rule can only report new tags, never a rebuild under the same tag; those arrive through `scripts/instance.sh up` (0010).
- Images are not pinned by digest and `docker-compose` is not a Dependabot ecosystem here. Digest pins would turn every upstream rebuild into a pull request to merge and deploy by hand, and Dependabot on `compose.yaml` would offer PostgreSQL major versions, which move the data (0010) and should be a decision.
