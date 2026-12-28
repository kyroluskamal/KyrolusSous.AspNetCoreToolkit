# Project & Module Dependencies

Generated automatically from `Src/**/*.csproj` (**143 projects** across **26 modules**).

> Open [project-dependencies.html](./project-dependencies.html) in a browser for an interactive, filterable dependency graph.

## Module-Level Dependency Graph (Mermaid)

```mermaid
flowchart LR
    subgraph L0["Layer 0"]
        Audit["Audit (5)"]
        Compression["Compression (8)"]
        DataProtection["DataProtection (14)"]
        FeatureManagement["FeatureManagement (3)"]
        Localization["Localization (3)"]
        Logging["Logging (3)"]
        Mapping["Mapping (3)"]
        Mediator["Mediator (4)"]
        OpenApi["OpenApi (2)"]
        RateLimiting["RateLimiting (2)"]
        Scheduling["Scheduling (3)"]
    end
    subgraph L1["Layer 1"]
        Caching["Caching (3)"]
        ExceptionHandling["ExceptionHandling (7)"]
        Storage["Storage (3)"]
    end
    subgraph L2["Layer 2"]
        Auth["Auth (26)"]
        Payments["Payments (12)"]
        Repositories["Repositories (7)"]
        Resilience["Resilience (2)"]
        Validation["Validation (9)"]
    end
    subgraph L3["Layer 3"]
        Elasticsearch["Elasticsearch (2)"]
        Gateway["Gateway (2)"]
        Http["Http (2)"]
        Notifications["Notifications (3)"]
        RabbitMQ["RabbitMQ (2)"]
    end
    subgraph L4["Layer 4"]
        CQRS["CQRS (9)"]
    end
    subgraph L5["Layer 5"]
        EndpointKit["EndpointKit (4)"]
    end
    Auth -->|"3"| Caching
    Auth --> ExceptionHandling
    CQRS -->|"2"| Caching
    CQRS -->|"2"| Elasticsearch
    CQRS --> Localization
    CQRS --> Mapping
    CQRS -->|"8"| Mediator
    CQRS -->|"2"| Repositories
    CQRS -->|"2"| Validation
    Caching --> Compression
    Elasticsearch --> Caching
    Elasticsearch --> Compression
    Elasticsearch --> Resilience
    EndpointKit -->|"3"| CQRS
    EndpointKit -->|"3"| Caching
    EndpointKit -->|"4"| ExceptionHandling
    EndpointKit --> Mediator
    EndpointKit --> Repositories
    EndpointKit -->|"3"| Validation
    ExceptionHandling -->|"2"| Localization
    Gateway -->|"2"| Auth
    Gateway --> RateLimiting
    Http --> Resilience
    Notifications --> Resilience
    Payments -->|"2"| Caching
    Payments --> ExceptionHandling
    Payments -->|"2"| Mediator
    RabbitMQ --> Compression
    RabbitMQ --> Resilience
    Repositories -->|"3"| Caching
    Repositories --> ExceptionHandling
    Resilience --> ExceptionHandling
    Resilience --> Mediator
    Storage --> Compression
    Validation --> Caching
    Validation -->|"2"| Localization
```

## Modules Summary

| Layer | Module | Projects | Depends On | Used By |
| ---: | --- | ---: | --- | --- |
| 0 | **Audit** | 5 | *(none)* | *(none)* |
| 0 | **Compression** | 8 | *(none)* | Caching, Elasticsearch, RabbitMQ, Storage |
| 0 | **DataProtection** | 14 | *(none)* | *(none)* |
| 0 | **FeatureManagement** | 3 | *(none)* | *(none)* |
| 0 | **Localization** | 3 | *(none)* | CQRS, ExceptionHandling, Validation |
| 0 | **Logging** | 3 | *(none)* | *(none)* |
| 0 | **Mapping** | 3 | *(none)* | CQRS |
| 0 | **Mediator** | 4 | *(none)* | CQRS, EndpointKit, Payments, Resilience |
| 0 | **OpenApi** | 2 | *(none)* | *(none)* |
| 0 | **RateLimiting** | 2 | *(none)* | Gateway |
| 0 | **Scheduling** | 3 | *(none)* | *(none)* |
| 1 | **Caching** | 3 | Compression | Auth, CQRS, Elasticsearch, EndpointKit, Payments, Repositories, Validation |
| 1 | **ExceptionHandling** | 7 | Localization | Auth, EndpointKit, Payments, Repositories, Resilience |
| 1 | **Storage** | 3 | Compression | *(none)* |
| 2 | **Auth** | 26 | Caching, ExceptionHandling | Gateway |
| 2 | **Payments** | 12 | Caching, ExceptionHandling, Mediator | *(none)* |
| 2 | **Repositories** | 7 | Caching, ExceptionHandling | CQRS, EndpointKit |
| 2 | **Resilience** | 2 | ExceptionHandling, Mediator | Elasticsearch, Http, Notifications, RabbitMQ |
| 2 | **Validation** | 9 | Caching, Localization | CQRS, EndpointKit |
| 3 | **Elasticsearch** | 2 | Caching, Compression, Resilience | CQRS |
| 3 | **Gateway** | 2 | Auth, RateLimiting | *(none)* |
| 3 | **Http** | 2 | Resilience | *(none)* |
| 3 | **Notifications** | 3 | Resilience | *(none)* |
| 3 | **RabbitMQ** | 2 | Compression, Resilience | *(none)* |
| 4 | **CQRS** | 9 | Caching, Elasticsearch, Localization, Mapping, Mediator, Repositories, Validation | EndpointKit |
| 5 | **EndpointKit** | 4 | CQRS, Caching, ExceptionHandling, Mediator, Repositories, Validation | *(none)* |
