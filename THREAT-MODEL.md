# Threat model: KyrolusSous.AspNetCoreToolkit
<!-- threat-model-format: 1 -->

## System
KyrolusSous.AspNetCoreToolkit is an Apache-2.0 collection of 140 .NET 11 / ASP.NET Core reusable NuGet libraries and Roslyn source generators (26 functional areas under `Src/`, lockstep-versioned via MinVer).
Consuming applications embed these packages into internet-facing APIs, reverse proxies, background workers, and multi-tenant SaaS services.
Application owners configure secrets, options, backing stores (PostgreSQL/EF Core, Marten, Redis, Elasticsearch, RabbitMQ, S3/filesystem, KMS/Vault, payment providers), and ASP.NET Core middleware ordering.
Per `Directory.Build.props`, only projects under `Src/` ship as NuGet packages; `Tests/` (unit tests, integration tests, `TestApp` harnesses, AOT checks, benchmarks), `docs/`, and `scripts/` do not ship.

## Principals
- P1 Unauthenticated remote client: Any internet caller reaching a consuming ASP.NET Core app or YARP gateway. Controls: HTTP method, path, query string, headers (`Host`, `Authorization`, `X-Api-Key`, `X-Forwarded-For`, `Accept-Encoding`, `Idempotency-Key`, tenant headers/subdomains), JSON/form bodies, and raw webhook payloads. Trusted for: nothing.
- P2 Authenticated tenant user / API key holder: A caller presenting a JWT, session, passkey, OAuth token, or API key issued by the consuming app. Controls: same HTTP inputs as P1 plus dynamic filter/sort/include/patch expressions and file upload names/streams. Trusted for: operations within their own tenant, roles, scopes, and active non-revoked session.
- P3 External upstream / webhook / broker peer: Payment gateways (Stripe, PayPal, Adyen, Paymob, Fawry, etc.), OAuth IdPs, RabbitMQ publishers, or upstream HTTP services. Controls: webhook payloads/signatures, OAuth callbacks, broker message envelopes/headers, and HTTP responses. Trusted for: actions authenticated by provider-specific signatures, TLS, or broker credentials.
- P4 Application developer / operator: Owner of the consuming ASP.NET Core app who wires DI options, signing keys, KMS/Vault credentials, route configs, and storage roots. Controls: `IOptions<T>`, route/endpoint configs, callbacks, and connection strings. Trusted for: secret custody and deliberate opt-in configuration, except where insecure defaults or footgun APIs silently weaken security.
- P5 Maintainer / CI pipeline: Repository contributors and GitHub Actions workflows publishing packages from `v*` tags. Controls: source code, `Directory.Packages.props`, and workflow files. Trusted for: release integrity.

## Assets
- A1 Authentication, session, and cryptographic secrets: JWT signing keys, refresh token hashes, API keys, DataProtection XML key rings, KMS/Vault credentials, and payment webhook secrets. Compromise enables full account or tenant takeover.
- A2 Tenant and authorization isolation: Per-tenant data in EF Core, Marten, Elasticsearch, Redis cache, and file/S3 storage, plus role/scope/impersonation boundaries. Compromise enables cross-tenant read/write or privilege escalation.
- A3 Payment and business state integrity: Webhook verification, idempotent mutations, and audit trails. Compromise enables forged payment confirmations, replay, or silent tampering.
- A4 Host filesystem, network perimeter, and availability: Local storage root, gateway upstream network (SSRF), memory/CPU (unbounded caches, decompression/query amplification), and secret redaction in logs/ProblemDetails.

## Wanted
- W1 Cross-tenant data access, tenant spoofing, or authorization/impersonation bypass via headers, claims, endpoints, or repositories. Where: S1, S3, S4. Why: violates A2 tenant and role isolation.
- W2 Authentication bypass, revoked token/session reuse, or weak cryptographic validation in JWT, API key, MFA, OAuth/OpenIddict, or HMAC flows. Where: S1, S2. Why: compromises A1 and grants unauthorized access.
- W3 Forged or replayed payment webhooks, fail-open signature checks, or cross-caller idempotency collisions. Where: S3, S5. Why: corrupts A3 payment and mutation integrity.
- W4 Path traversal, arbitrary file overwrite/deletion, or unauthenticated ciphertext tampering in storage, caching, or DataProtection key backup/KMS flows. Where: S6, S7. Why: compromises A1, A2, and A4.
- W5 Server-side request forgery (SSRF), host/header injection, or rate-limit bypass via spoofed proxy headers in gateway, rate limiting, and outbound HTTP helpers. Where: S2. Why: breaches A4 network perimeter and availability controls.
- W6 Injection (SQL/LINQ/Elasticsearch query/filter/sort) or sensitive data leakage (secrets, stack traces, connection strings) in generated endpoints, error responses, logs, or audit records. Where: S3, S4, S9. Why: leaks A1/A2 data or alters queries.
- W7 Unauthenticated denial of service via unbounded in-memory caches, regex backtracking, compression/payload amplification, or broker consumer starvation. Where: S2, S4, S7, S8. Why: degrades A4 availability.
- W8 Insecure-by-default library options (fail-open verification, plaintext transport, overly permissive fallbacks) that expose consuming apps unless explicitly hardened. Where: S1, S2, S5, S7, S8. Why: library consumers rely on safe defaults.

## Not wanted
- N1 Defects confined exclusively to test projects (`Tests/**`: unit tests, integration tests, `TestApp` hosts, AOT harnesses, and benchmarks) or local helper scripts unless they also affect shipped `Src/` packages or CI release security. Reason: does not ship as a NuGet package. Source: Owner decision and `Directory.Build.props` (`IsToolkitPackage`).

## Validation
- V1 Every finding must name the affected `Src/` file and symbol, the public API or HTTP entry point, the untrusted principal (`P1`–`P3`, or `P4` for insecure defaults) controlling the input, and the exact path to the sink or bypassed control.
- V2 Findings about insecure defaults must show the default option value in code and explain why a standard consuming app using the documented registration extension is vulnerable without explicit opt-in.
- V3 Denial-of-service findings count only when an unauthenticated or low-privilege remote caller (`P1`/`P2`) triggers unbounded memory, CPU, or disk growth with small request volume.
- V4 Verify code changes or reproductions with `dotnet test` against the relevant suite in `Tests/UnitTests/<Area>` or `Tests/IntegrationTests/`, or run `bash scripts/library-quality.sh` for full coverage gates.

## Surfaces
### S1 Authentication, Sessions, Tokens & Multi-Tenancy
- paths: `Src/Auth/**`
- reached by: P1, P2, P3, P4
- input: Bearer JWTs, refresh tokens, `X-Api-Key` / `Authorization: ApiKey` / query API keys, OAuth/OpenIddict callbacks, passkey/MFA/magic-link payloads, tenant headers/subdomains/claims.
- invariants:
  - I1 Symmetric JWT and user-token signing keys require at least 32 non-whitespace characters (256 bits) with no hardcoded defaults, and user tokens bind `TenantId` alongside `UserId`, `Purpose`, and `SecurityStamp`. Enforced: `Src/Auth/KyrolusSous.Auth.Jwt/JwtServiceCollectionExtensions.cs` `AddKyrolusJwtAuth`, `Src/Auth/KyrolusSous.Auth.Tokens/KyrolusUserTokenOptions.cs`, `Src/Auth/KyrolusSous.Auth.Tokens/IKyrolusUserTokenService.cs`.
  - I2 Custom `user.Claims` and `additionalClaims` are sanitized against reserved core identity/tenant/role claims and sensitive claim names across JWT, OpenIddict, ClaimsPrincipalFactory, ExternalLogin, and Impersonation; scope-based role/profile gating does not fail open on empty scopes. Enforced: `Src/Auth/KyrolusSous.Auth.Abstractions/KyrolusClaimSanitizer.cs`, `Src/Auth/KyrolusSous.Auth.Jwt/KyrolusJwtTokenService.cs`, `Src/Auth/KyrolusSous.Auth.Runtime/KyrolusClaimsPrincipalFactory.cs`, `Src/Auth/KyrolusSous.Auth.OpenIddict/KyrolusUserInfoResult.cs`.
  - I3 Refresh token hash verification uses constant-time comparison and bounds input lengths; MFA recovery codes use salted PBKDF2-HMAC-SHA256 (min 10 chars), TOTP supports monotonic single-use time-step validation, and WebAuthn passkeys enforce `expectedUserId`, reject `crossOrigin: true` by default, preserve `IsUserVerified`, and advance `SignCount` atomically. Enforced: `Src/Auth/KyrolusSous.Auth.Jwt/KyrolusJwtTokenService.cs`, `Src/Auth/KyrolusSous.Auth.Mfa/KyrolusRecoveryCodeService.cs`, `Src/Auth/KyrolusSous.Auth.Mfa/KyrolusTotpService.cs`, `Src/Auth/KyrolusSous.Auth.Passkeys/KyrolusPasskeyService.cs`.
  - I4 Revoked bearer tokens fail closed in `KyrolusTokenRevocationMiddleware` (requiring `IKyrolusTokenBlacklist`), retain JTI revocations across JWT `ClockSkew` (5 min default) across InMemory/Cache/EF/Marten blacklists, validate `actor_id` for impersonated principals, and fail closed on missing/unparseable `iat`. Enforced: `Src/Auth/KyrolusSous.Auth.TokenRevocation/KyrolusTokenRevocationMiddleware.cs`, `Src/Auth/KyrolusSous.Auth.TokenRevocation/KyrolusTokenRevocationValidator.cs`, `Src/Auth/KyrolusSous.Auth.EntityFramework/KyrolusEfTokenBlacklist.cs`, `Src/Auth/KyrolusSous.Auth.Marten/KyrolusMartenTokenBlacklist.cs`.
  - I5 Duplicate API key headers/query parameters, inactive keys, and expired keys fail authentication; `[KyrolusRequirePermission]` supplies `KyrolusPermissionRequirement` via `IAuthorizationRequirementData`. Enforced: `Src/Auth/KyrolusSous.Auth.ApiKey/KyrolusApiKeyAuthenticationHandler.cs`, `Src/Auth/KyrolusSous.Auth.Permissions/KyrolusRequirePermissionAttribute.cs`.
  - I6 Multi-tenancy disables Host-header subdomain resolution, anonymous bypass, and SuperAdmin bypass by default; tenant resolvers fail closed on exceptions and reject `.`/`..`/dot-bounded traversal segments; `KyrolusTenantEndpointFilter` requires authentication (HTTP 401) and configured `ClaimType` match; `KyrolusImpersonationService` enforces caller role, target active/protected-role, and tenant boundaries. Enforced: `Src/Auth/KyrolusSous.Auth.MultiTenancy/KyrolusTenantEndpointFilter.cs`, `Src/Auth/KyrolusSous.Auth.MultiTenancy/KyrolusTenantIdValidator.cs`, `Src/Auth/KyrolusSous.Auth.Impersonation/IKyrolusImpersonationService.cs`.
  - I6a OpenIddict endpoints block impersonated sessions on `/connect/authorize`, enforce lockout and `RequireConfirmedEmail`, prevent scope escalation on stored grants, require OpenIddict token auth + `openid` scope on `/connect/userinfo`, and require `id_token_hint` on `GET /connect/logout`; external login linking requires confirmed active local email in the same tenant, enforces Google `hd` server-side and non-empty Microsoft `Tenant`, and binds custom scheme names. Enforced: `Src/Auth/KyrolusSous.Auth.OpenIddict/KyrolusOpenIddictEndpoints.cs`, `Src/Auth/KyrolusSous.Auth.Runtime/KyrolusExternalLoginHandler.cs`, `Src/Auth/KyrolusSous.Auth.Google/GoogleAuthExtensions.cs`, `Src/Auth/KyrolusSous.Auth.MicrosoftAccount/MicrosoftAuthExtensions.cs`.
  - I6b Sessions, MagicLink, Passkeys, and BruteForceGuard bound in-memory state, register scoped services when backed by scoped EF/Marten stores, enforce atomic single-use magic-link consumption, prevent revoked session resurrection, enforce normalized identity uniqueness, and use atomic monotonic lockout increments. Enforced: `Src/Auth/KyrolusSous.Auth.Sessions/KyrolusCacheSessionStore.cs`, `Src/Auth/KyrolusSous.Auth.MagicLink/KyrolusCacheMagicLinkStore.cs`, `Src/Auth/KyrolusSous.Auth.EntityFramework/KyrolusEfAuthUserStore.cs`, `Src/Auth/KyrolusSous.Auth.Marten/KyrolusMartenAuthUserStore.cs`.
- sinks: `ClaimsPrincipal` creation, token issuance, session/blacklist stores, impersonation principal switching, EF/Marten auth stores.

### S2 Reverse Proxy, Rate Limiting & Outbound HTTP
- paths: `Src/Gateway/**`, `Src/RateLimiting/**`, `Src/Http/**`
- reached by: P1, P2, P4
- input: Inbound HTTP host/headers/paths/query parameters, forwarded client IP headers, API keys at gateway edge, outbound `HttpRequestMessage` URIs and bodies.
- invariants:
  - I7 Gateway route host patterns reject URI schemes, path slashes, query strings, fragments, whitespace, and `..`. Enforced: `Src/Gateway/KyrolusSous.Gateway.Abstractions/KyrolusHostValidator.cs` `Validate`.
  - I8 Gateway routes marked API-key-required validate keys via hashed allowlist or `IKyrolusApiKeyValidator` (rejecting query keys by default and duplicate headers/params, stripping forwarded secrets, and executing before tenant/mock/maintenance/client-cert/method-override transforms) and short-circuit unauthorized requests with HTTP 401. Enforced: `Src/Gateway/KyrolusSous.Gateway.Yarp/Transforms/KyrolusApiKeyTransformProvider.cs` `Apply`, `Src/Gateway/KyrolusSous.Gateway.Yarp/Extensions/ServiceCollectionExtensions.cs` `AddKyrolusYarpGateway`.
  - I8a Gateway edge cache bypasses authenticated/credentialed requests and security-gated routes (API key, tenant, client-cert, IP filter, active method override/canary), honors `Set-Cookie`/`Cache-Control`/`Vary`, bounds cache and buffering memory, and uses length-prefixed SHA-256 keys. Enforced: `Src/Gateway/KyrolusSous.Gateway.Yarp/Caching/KyrolusEdgeCacheMiddleware.cs` `InvokeAsync`.
  - I8b Gateway client-certificate forwarding strips untrusted `X-Client-Cert-*` headers and forwards only after Certificate authentication or full `X509Chain` + ClientAuth EKU + validity verification; tenant routing disables subdomain fallback by default, requires non-wildcard `Match.Hosts` when enabled, and enforces authenticated caller `tenant_id`/`tenant` claim match (HTTP 403 on mismatch). Enforced: `Src/Gateway/KyrolusSous.Gateway.Yarp/Transforms/KyrolusClientCertTransformProvider.cs` `Apply`, `Src/Gateway/KyrolusSous.Gateway.Yarp/Transforms/KyrolusTenantRoutingTransformProvider.cs` `Apply`.
  - I9 Outbound/inbound HMAC request signature verification uses constant-time comparison over timestamp, HTTP method, path+query, and SHA-256 body hash. Enforced: `Src/Http/KyrolusSous.Http.Core/KyrolusHttpServices.cs` `KyrolusHmacSigner.VerifySignature`.
  - I10 Network rate-limit IP extraction fails closed to `Connection.RemoteIpAddress` unless a non-null `isTrustedProxy` predicate accepts the connecting IP and the forwarded header parses as a valid `IPAddress`. Enforced: `Src/RateLimiting/KyrolusSous.RateLimiting/PartitionKeys/KyrolusRateLimitPartitionKeys.Network.cs` `GetClientIpKey`.
- sinks: YARP upstream forwarding, `HttpClient.SendAsync`, bearer token propagation, rate-limiter partition tables, edge response caching.

### S3 Generated & Runtime Endpoints, OpenAPI, Validation & Exception Handling
- paths: `Src/EndpointKit/**`, `Src/OpenApi/**`, `Src/ExceptionHandling/**`, `Src/Validation/**`
- reached by: P1, P2, P4
- input: Route IDs, JSON bodies (`TModel`, bulk arrays, `PATCH` dictionaries), query parameters (`filter`, `includedProps`, `includeGraph`, `fields`, `includeDeleted`), `Idempotency-Key` headers, thrown exceptions.
- invariants:
  - I11 Every mapped CRUD endpoint applies configured authorization metadata and endpoint policies, and idempotency keys are SHA-256 scoped by tenant and user identity (or remote IP when anonymous). Enforced: `Src/EndpointKit/KyrolusSous.EndpointKit.Core/BaseKyrolusModule/DefaultRouteMapper.cs` `MapEndpoints`, `Src/EndpointKit/KyrolusSous.EndpointKit.Core/BaseKyrolusModule/KyrolusEndpointPolicies.cs` `KyrolusIdempotencyEndpointFilter.BuildCacheKey`.
  - I12 Error metadata sanitizer filters response metadata against `MetadataAllowList` or strips keys matching `SensitiveMetadataKeys` (including nested dictionaries) when `SanitizeMetadata` is enabled. Enforced: `Src/ExceptionHandling/KyrolusSous.ExceptionHandling.Runtime/KyrolusDefaultErrorMetadataSanitizer.cs` `Sanitize`.
- sinks: Minimal API route handlers, JSON deserialization, `IKyrolusIdempotencyStore`, ProblemDetails HTTP responses, OpenAPI/SwaggerUI exposure.

### S4 Data Access, CQRS & Search Queries
- paths: `Src/Repositories/**`, `Src/CQRS/**`, `Src/Elasticsearch/**`
- reached by: P2, P4
- input: Dynamic filter property names/values/operators, dynamic sort strings, include graphs, entity keys, soft-delete flags, Elasticsearch search/index parameters, CQRS commands/queries.
- invariants:
  - I13 Dynamic EF filters and sorts resolve target properties strictly via `typeof(TEntity).GetProperty`, cap parsed sort fields and sort cache entries, and build typed LINQ expression trees rather than raw SQL concatenation. Enforced: `Src/Repositories/KyrolusSous.Repositories.EF.Runtime/Dynamic/KyrolusDynamicQueryExtensions.cs` `ApplyDynamicSort`, `ApplyDynamicFilter`.
- sinks: EF Core SQL queries, Marten PostgreSQL document queries, Elasticsearch query/index/snapshot APIs, CQRS cache/saga stores.

### S5 Payment Gateways & Webhook Ingestion
- paths: `Src/Payments/**`
- reached by: P1, P2, P3, P4
- input: Inbound provider webhook HTTP payloads and signature headers (`Stripe-Signature`, etc.), checkout/refund/subscription parameters, Apple Pay encrypted payloads.
- invariants:
  - I14 All webhook handlers fail closed without configured secrets/verification (Square HMAC-SHA256, Mollie API lookup, Mock secret, Adyen full-batch escaped HMAC + `merchantAccountCode`, Klarna dedicated webhook Basic Auth credentials, Fawry/Paymob strict required field types + minimal verified `RawPayload`, PayPal `PAYPAL-TRANSMISSION-TIME` freshness, Checkout/Tap/Stripe/Adyen strict event allowlists and `TimestampUtc` extraction); `KyrolusWebhookEvent.TimestampUtc` defaults to `DateTimeOffset.MinValue`. Enforced: `Src/Payments/KyrolusSous.Payments.Abstractions/KyrolusPaymentModels.cs`, `Src/Payments/KyrolusSous.Payments.Abstractions/KyrolusPaymentSecurityHelper.cs`, `Src/Payments/KyrolusSous.Payments.Square/KyrolusSquareWebhookHandler.cs`, `Src/Payments/KyrolusSous.Payments.Adyen/KyrolusAdyenWebhookHandler.cs`, `Src/Payments/KyrolusSous.Payments.Stripe/KyrolusStripeWebhookHandler.cs`.
  - I14a Webhook ingestion enforces a 1 MiB body limit before signature verification, allowlists only `hmac` from query strings, scopes replay-protector keys by canonical provider name, bounds in-memory `_seenEvents`, and serializes distributed replay checks with `IKyrolusDistributedLockProvider` (or local CAS gate). Enforced: `Src/Payments/KyrolusSous.Payments.Core/KyrolusPaymentWebhookEndpointRouteBuilderExtensions.cs`, `Src/Payments/KyrolusSous.Payments.Core/KyrolusDefaultWebhookReplayProtector.cs`.
  - I14b Provider HTTP clients validate and escape path/query identifiers via `KyrolusPaymentSecurityHelper`, scale minor units via `KyrolusCurrencyHelper.ToSmallestUnit`, sanitize error bodies, fail closed on unimplemented capture/cancel/status methods, enforce ownership checks on Stripe/in-memory vaults, attach `Idempotency-Key` headers on mutating Stripe calls, and never coerce HTTP/API errors into `Succeeded`/`Active`/`Trailing`/`Cancelled`. Enforced: `Src/Payments/KyrolusSous.Payments.Stripe/KyrolusStripePaymentProvider.cs`, `Src/Payments/KyrolusSous.Payments.PayPal/KyrolusPayPalPaymentProvider.cs`, `Src/Payments/KyrolusSous.Payments.Adyen/KyrolusAdyenPaymentProvider.cs`.
  - I14c Default `Payments.Core` engines fail closed without real PSP/TSP/VAU/HttpClient integrations (`DirectDebitMandateEngine`, `CardAccountUpdater`, `NetworkTokenizationEngine`, `BinLookupProvider`, `PaymentWebhookDispatcher`, `ThreeDSecureEngine`), block SSRF webhook destinations, use disjoint bounded idempotency keys, enforce CAS loops and positive/currency bounds on balances, coupons, reserves, refunds, split tender, invoices, reconciliation, surcharges, and metered billing, and prefer exact currency matches over `*` in `KyrolusPaymentFactory`. Enforced: `Src/Payments/KyrolusSous.Payments.Core/KyrolusCachePaymentIdempotencyStore.cs`, `Src/Payments/KyrolusSous.Payments.Core/KyrolusDefaultPaymentWebhookDispatcher.cs`, `Src/Payments/KyrolusSous.Payments.Core/KyrolusDefaultGiftCardPassEngine.cs`.
- sinks: Payment provider HTTP APIs, webhook event dispatch, payment idempotency/vault stores, refund/capture state transitions.

### S6 Data Protection & Key Management
- paths: `Src/DataProtection/**`
- reached by: P4, P3 (KMS/Vault/storage backends)
- input: Protected payloads, DataProtection XML key ring documents, key friendly names, backup directory paths, KMS/Vault/Redis/EF/Marten configuration.
- invariants:
  - I15 AWS KMS and GCP KMS XML key encryption use AES-256-GCM with a random 12-byte nonce per key, bind canonical AAD (key ID, encrypted data key, and AWS encryption context) into AES-GCM/KMS, verify XML envelope key identifiers match configured options, replace DI client/options consistently with `XmlEncryptor`, and zero plaintext key/XML/stream buffers in `finally` blocks. Enforced: `Src/DataProtection/KyrolusSous.DataProtection.AwsKms/KyrolusAwsKmsXmlEncryptor.cs`, `Src/DataProtection/KyrolusSous.DataProtection.GoogleKms/KyrolusGcpKmsXmlEncryptor.cs`.
  - I15a Vault Transit XML encryption enforces absolute HTTPS `VaultAddress`, rejects empty/unmatched/traversal `<mountPath>` and `<keyName>` segments (URL-escaped), disables automatic redirects on its default `HttpClient` so `X-Vault-Token` is never forwarded, zeroes plaintext XML byte buffers, and requires an explicit non-empty `KeyName`. Enforced: `Src/DataProtection/KyrolusSous.DataProtection.Vault/KyrolusVaultXmlEncryptor.cs`, `Src/DataProtection/KyrolusSous.DataProtection.Vault/ServiceCollectionExtensions.cs`, `Src/DataProtection/KyrolusSous.DataProtection.Vault/KyrolusVaultOptions.cs`.
  - I15b `KyrolusDataProtectionOptions.ApplicationName` has no shared `"default"` fallback, `UseMachineStore` defaults to `false`, Redis/Azure Blob default storage names require explicit/non-default `ApplicationName` scoping, `ProtectWithExpiry`/`ProtectObject<T>`/`ProtectObjectWithExpiry<T>` derive disjoint sub-purposes, `CreateProtector<T>` uses hierarchical purpose chaining, and stream encryption (`v2`) binds a random `streamId`, monotonic `chunkIndex`, and authenticated `isFinal` flag while clearing pooled/plaintext buffers. Enforced: `Src/DataProtection/KyrolusSous.DataProtection.Abstractions/KyrolusDataProtectionOptions.cs`, `Src/DataProtection/KyrolusSous.DataProtection.Abstractions/KyrolusKeyProtectionOptions.cs`, `Src/DataProtection/KyrolusSous.DataProtection.Runtime/KyrolusDataProtectionExtensions.cs`, `Src/DataProtection/KyrolusSous.DataProtection.Runtime/KyrolusDataProtectionStreamExtensions.cs`.
  - I16 Key backup export, escrow sinks, CLI export, and FileSystem directory creation apply owner-only permissions (`0700`/`0600` on Unix) and atomic writes where applicable; encrypted escrow binds `PayloadPrefix` + `keyId` via AES-GCM AAD and zeroes plaintext/decoded key buffers; EF `UseDataProtectionEncryption` uses `FullName` and rejects non-string `[KyrolusEncrypted]` properties; Redis refresh messages cap size/identifier length and listener throttles by `MinimumInterval`. Enforced: `Src/DataProtection/KyrolusSous.DataProtection.Runtime/KyrolusDataProtectionKeyBackupService.cs`, `Src/DataProtection/KyrolusSous.DataProtection.Runtime/KyrolusEncryptedFileKeyEscrowSink.cs`, `Src/DataProtection/KyrolusSous.DataProtection.EntityFramework/ModelBuilderExtensions.cs`, `Src/DataProtection/KyrolusSous.DataProtection.Redis/KyrolusRedisKeyRingRefreshNotifier.cs`.
- sinks: Local filesystem XML export/import, KMS/KeyVault/Vault RPCs, cryptographic key persistence (Redis/EF/Marten/Azure Blob).

### S7 File Storage, Caching & Compression
- paths: `Src/Storage/**`, `Src/Caching/**`, `Src/Compression/**`
- reached by: P1, P2, P4
- input: Container and blob names, multipart upload session IDs, byte/stream payloads, cache keys and serialized values, `Accept-Encoding` headers.
- invariants:
  - I17 Local file storage rejects traversal segments, colons, rooted paths, trailing dots/whitespace, `.multipart` aliases, and symlinks/reparse points; enforces canonical `Path.GetFullPath` containment within `_rootPath` and `.multipart`; binds multipart sessions via `.session.json` with duplicate/missing/size/ETag checks; streams ranges via `BoundedReadStream`; cleans `.tmp.*` files; throws on `GetPresignedUrlAsync`; omits host paths from `FileNotFoundException`; caps `ListBlobsAsync`; and avoids `text/html` MIME types. Storage decorators dispose inner streams, enforce `maxBytes` bounds on buffering/decompression, bind `DataProtection` sub-purposes to `(containerName, blobName)`, re-encrypt on copy/move, and block bypassing range/presigned calls. S3 storage validates buckets/keys/expiry, enforces `DefaultBucket`/`AllowedBuckets` and HTTPS `ServiceUrl` (unless `AllowInsecureHttp`), falls back to default AWS credential chain when keys are empty, disposes `GetObjectResponse`, paginates `ListBlobsAsync`, and propagates non-404 `DeleteAsync` errors. Enforced: `Src/Storage/KyrolusSous.Storage.FileSystem/KyrolusFileStorageProvider.cs`, `Src/Storage/KyrolusSous.Storage.Abstractions/KyrolusStorageDecorators.cs`, `Src/Storage/KyrolusSous.Storage.S3/KyrolusS3StorageProvider.cs`.
  - I18 AES cache payload transformer validates 16/24/32-byte keys and uses authenticated encryption (AES-GCM with random 12-byte nonce by default; HKDF-derived Encrypt-then-MAC AES-CBC + HMAC-SHA256 when a static IV is configured). Enforced: `Src/Caching/KyrolusSous.Caching.Abstractions/KyrolusAesCachePayloadTransformer.cs` `Transform`, `Restore`.
  - I19 Response compression middleware skips HTTPS requests unless `EnableForHttps` is true, and skips `HEAD`/`OPTIONS`/`TRACE` and configured `ExcludedPaths`. Enforced: `Src/Compression/KyrolusSous.Compression.Core/KyrolusResponseCompressionMiddleware.cs` `ShouldProcessRequest`.
- sinks: Local filesystem read/write/delete, S3 object APIs, Redis/MessagePack deserialization, HTTP response stream compression.

### S8 Messaging, Scheduling & Notifications
- paths: `Src/RabbitMQ/**`, `Src/Scheduling/**`, `Src/Notifications/**`
- reached by: P2, P3, P4
- input: RabbitMQ message bodies, routing keys, AMQP headers/trace context, scheduled job descriptors, email recipients/headers/HTML bodies/attachments.
- invariants:
  - I20 RabbitMQ consumer channels configure explicit `PrefetchCount` QoS limits before starting consumption, and SMTP notification options default to TLS on submission port 587. Enforced: `Src/RabbitMQ/KyrolusSous.RabbitMQ.Runtime/Services/KyrolusRabbitMQConsumerBackgroundService.cs` `ExecuteAsync`, `Src/Notifications/KyrolusSous.Notifications.Smtp/KyrolusSmtpEmailSender.cs` `KyrolusSmtpOptions`.
- sinks: Message deserialization and handler invocation, Redis scheduling store, outbound SMTP (`SmtpClient.SendMailAsync`) and notification providers.

### S9 Observability, Logging, Audit & Supporting Libraries
- paths: `Src/Logging/**`, `Src/Audit/**`, `Src/FeatureManagement/**`, `Src/Localization/**`, `Src/Mapping/**`, `Src/Mediator/**`, `Src/Resilience/**`
- reached by: P1, P2, P4
- input: Log templates/properties, exception messages and `Exception.Data`, audited EF entity changes, feature flags, localization JSON files, Roslyn source-generator inputs.
- invariants:
  - I21 Exception log sanitization redacts connection-string secrets (`password`, `pwd`, `secret`, `token`, `api_key`) with a 500 ms regex timeout before applying `IKyrolusStringRedactor`. Enforced: `Src/Logging/KyrolusSous.Logging.Core/Exceptions/KyrolusExceptionSanitizer.cs` `SanitizeMessage`.
  - I22 EF audit interception omits properties decorated with `[KyrolusAuditIgnore]` from recorded audit entries. Enforced: `Src/Audit/KyrolusSous.Audit.Core/KyrolusAuditServices.cs` `CreateAuditEntries`.
- sinks: Log sinks (console/file/OTLP/Serilog), audit persistence stores, reflection/assembly loading in logging/mediator setup, Roslyn code generation.

### S10 Build, Packaging & CI Pipeline
- paths: `.github/workflows/**`, `Directory.Build.props`, `Directory.Packages.props`, `scripts/**`
- reached by: P5
- input: Pull request diffs, Git tags (`v*`), central NuGet package versions, Python/Bash CI scripts.
- invariants:
  - I23 Package versions are managed centrally with transitive pinning enabled (`CentralPackageTransitivePinningEnabled=true`). Enforced: `Directory.Packages.props` `ManagePackageVersionsCentrally`.
  - I24 Only projects under `Src/` are marked packable (`IsToolkitPackage=true`), and CI verifies generated documentation blocks are in sync. Enforced: `Directory.Build.props` `IsToolkitPackage`, `.github/workflows/quality-gates.yml` `docs`.
- sinks: NuGet package publishing, GitHub Actions runners, transitive dependency resolution.

## Global invariants
- G1 Central NuGet dependency pinning applies across all shipped `Src/` packages via `Directory.Packages.props`. Enforced: `Directory.Packages.props` `CentralPackageTransitivePinningEnabled`.
- G2 Shipping scope is strictly derived from the `Src/` directory boundary so test harnesses and benchmarks are never packed. Enforced: `Directory.Build.props` `IsToolkitPackage`.
