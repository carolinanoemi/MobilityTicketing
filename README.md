# MobilityTicketing

Semester project for Database Design (DBD), fall 2026. Builds a ticketing system for public transport step by step across lectures 1-11.

## Setup

```bash
docker compose up -d
```

Database at `localhost:5432`, user `mobility`, database `mobility`, password `mobility`.

Each lecture that needs extra services has its own compose file:

```bash
docker compose -f compose-concurrency.yaml up -d      # lecture 9
docker compose -f compose-replica-set.yaml up -d       # lecture 10
docker compose -f compose-cloud-storage.yaml up -d     # lecture 11
```

Reset any lab: `docker compose -f <file> down` then `up -d`.

## Repo structure

| Folder | What's in it |
|--------|-------------|
| `database/postgres/` | Schema, migrations, seed data, queries, experiments |
| `database/mongodb/` | Document model and search queries (lecture 5) |
| `database/redis/` | Cache lab and Lua scripts (lecture 6) |
| `src/` | C# application code (CQRS read models, etc.) |
| `src-cloud-storage/` | Report workflow with S3 + PostgreSQL (lecture 11) |
| `docs/` | Evidence, design notes, lecture notes |
| `docs-concurrency/` | Concurrency control evidence (lecture 9) |
| `docs-replica-set/` | MongoDB replica set evidence (lecture 10) |
| `docs-cloud-storage/` | Cloud storage evidence (lecture 11) |
| `queries/` | Query optimization experiments (lecture 8) |
| `scripts-replica-set/` | MongoDB failover scripts (lecture 10) |
| `fixtures-cloud-storage/` | Test data for report workflow (lecture 11) |
| `sql/` | Booking functions and lock variants (lecture 9) |

## Assignments

- [Compulsory Assignment 1 review guide](REVIEW-GUIDE-CA1.md) (lectures 1-4)
- [Compulsory Assignment 2 review guide](REVIEW-GUIDE.md) (lectures 5-9, with links to 10-11)
