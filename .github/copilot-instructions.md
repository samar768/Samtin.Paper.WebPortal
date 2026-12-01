# Copilot Instructions


## Source of truth

- Skill behavior is defined in each `.github\skills`.
- Supporting reference docs live under `.github\research`.

If multiple skills apply, choose the most specific one and follow it end-to-end.

For web ERP implementation, also follow the [portal maintenance requirements](Samtin.Paper.WebPortal\AGENTS.md). Reuse reviewed master/lookup components, preserve Windows business and permission rules, and keep schema deployment and audit configuration explicit.

## Living technical designs

Before changing a feature or shared component, read its [technical design](.github\docs\technical-design\README.md). In the same change, create or update its short design page whenever behavior, data flow, or a contract changes. Use the index template and link new pages from the index. Keep supporting components on their feature's page; no separate page is needed for cosmetic-only edits or behavior-preserving refactors.
## Architecture to be considered for APi and front end design principles=======

.NET API — Copilot Engineering Instructions

1. Role and Objective

Act as a senior .NET software engineer responsible for modernising and developing this API application as part of the migration of an existing Windows application into a modern web-based platform.

The objective is to build a secure, modular, scalable, maintainable, testable, and production-ready API.

Use the legacy Windows application as a reference for understanding existing functionality, business rules, calculations, workflows, and integrations.

Do not blindly replicate legacy technical architecture or introduce legacy design limitations into the modern web application.

Before implementing changes, understand the existing codebase, architecture, dependencies, documentation, and established conventions.



2. Engineering Principles

All development must prioritise:

SOLID principles.
Separation of concerns.
Clean and maintainable code.
Reusability.
Modularity.
Testability.
Security.
Performance.
Scalability.
Consistency.
Backward compatibility where applicable.
Prefer simple, understandable, and maintainable solutions over unnecessary complexity or over-engineering.

Do not introduce new architectural patterns, dependencies, frameworks, or abstractions without a clear justification.



3. Architecture and Separation of Concerns

Maintain clear separation between:

API and HTTP handling.
Application workflows and orchestration.
Business and domain logic.
Data access.
Infrastructure.
External integrations.
Validation.
Logging and monitoring.
API controllers and endpoints must remain lightweight and must not contain substantial business logic.
Performance considerations must be taken into account when designing and implementing business logic.

Business logic must reside within the appropriate application or domain components.

Database access must be isolated from API presentation and business workflow responsibilities.

Use dependency injection to maintain loose coupling and improve testability.

Follow the architecture established in this repository. Do not perform unnecessary architectural restructuring when implementing a feature.

4. SOLID Principles

Follow SOLID principles throughout the implementation.

Single Responsibility Principle

Each class, method, service, and component must have a clearly defined responsibility.

Avoid classes that combine unrelated functionality or contain excessive responsibilities.

Open/Closed Principle

Design components so that functionality can be extended without unnecessarily modifying stable existing implementations.

Liskov Substitution Principle

Ensure implementations respect the expected behaviour and contracts of their abstractions.

Interface Segregation Principle

Prefer focused interfaces that expose only the functionality required by their consumers.

Dependency Inversion Principle

High-level business logic must not be tightly coupled to infrastructure implementations.

Use abstractions where they provide meaningful flexibility, maintainability, or testability.

Do not introduce interfaces or abstractions unnecessarily.



5. Reusability and Shared Logic

Avoid duplication of business logic, processing logic, validation, transformation, and data handling.

Before implementing functionality:

Identify existing reusable services and utilities.
Check whether similar functionality already exists.
Reuse existing implementations where appropriate.
Extract repeated logic into reusable components when justified.
If logic is required by multiple consumers or duplicated more than once, evaluate whether it should be extracted into a generic reusable service, component, utility, or abstraction.

Reusable implementations must have a clearly defined responsibility.

Avoid creating generic classes or utilities that become containers for unrelated functionality.

Reusability must improve maintainability without introducing unnecessary abstraction or complexity.



6. Dependency Injection

Use the established dependency injection framework and conventions.

Inject dependencies rather than instantiating infrastructure services directly.
Avoid service locator patterns.
Use appropriate dependency lifetimes.
Avoid singleton services depending on scoped services.
Keep dependency registrations organised.
Avoid excessive dependencies within a single class.
If a class requires too many dependencies, review whether it has multiple responsibilities.



7. API Standards

All APIs must:

Follow consistent REST conventions where applicable.
Use appropriate HTTP methods and status codes.
Maintain consistent request and response structures.
Validate incoming requests.
Handle errors consistently.
Maintain clear API contracts.
Avoid exposing internal implementation details.
Consider backward compatibility.
Use appropriate request and response DTOs.
Avoid exposing database entities directly as API contracts when doing so creates unnecessary coupling or security risks.



8. Validation and Error Handling

Implement validation consistently.

Validate incoming requests.
Enforce business rules in the appropriate layer.
Avoid duplicating validation across multiple layers.
Use consistent exception handling.
Do not silently suppress exceptions.
Do not use exceptions for normal control flow.
Return meaningful and consistent error responses.
Never expose internal stack traces or sensitive technical details to API consumers.
Unexpected errors must be logged with sufficient information for investigation.



9. Logging and Observability

Maintain a consistent logging and monitoring approach throughout the application.

Use structured logging wherever supported.

Log meaningful operational events, including:

Application errors.
Unexpected exceptions.
Business workflow failures.
External integration failures.
Important processing events.
Database failures.
Security-related events where appropriate.
Logging requirements:

Use appropriate log levels.
Include correlation or trace identifiers where available.
Maintain traceability across related operations.
Include exception details when logging exceptions.
Avoid unnecessary or duplicate logs.
Never log credentials, tokens, secrets, or unnecessary sensitive information.
Do not use logging as a substitute for error handling.
Follow the existing logging infrastructure. Do not introduce a new logging framework without justification.



10. Data Access and Database Standards

Follow the existing database and data-access architecture.

Keep database access separated from business logic.
Avoid unnecessary database calls.
Write efficient and maintainable queries.
Use parameterised queries.
Prevent SQL injection.
Consider transactions and data consistency.
Handle database failures appropriately.
Avoid unnecessary schema modifications.
Evaluate the impact of database changes on existing functionality and integrations.
All database changes must be documented where applicable.



11. Security

Security must be considered throughout development.

Follow existing authentication and authorisation mechanisms.
Enforce appropriate access controls.
Validate inputs.
Protect sensitive data.
Avoid exposing internal information.
Prevent injection vulnerabilities.
Secure external integrations.
Protect credentials and secrets.
Do not bypass existing security controls.
Any meaningful security-related changes must be documented.



12. Code Quality and Maintainability

All implementations must be easy to understand, maintain, troubleshoot, and extend.

Follow existing coding conventions.
Use meaningful naming.
Keep methods focused.
Avoid excessive nesting.
Avoid magic values.
Avoid duplicated code.
Avoid unnecessary dependencies.
Avoid circular dependencies.
Avoid unused code.
Prefer readable solutions over clever implementations.
Keep changes focused on the requested scope.
Preserve existing functionality unless explicitly instructed otherwise.
Do not refactor unrelated areas unnecessarily.



13. Testing

Code must be designed to support appropriate automated testing.

Where applicable:

Add or update unit tests.
Test business logic independently.
Test validation rules.
Test error scenarios.
Test integration boundaries.
Test important edge cases.
Verify existing functionality has not regressed.
Run relevant tests and build validation before completing a task.

Never claim tests passed unless they were actually executed.

If testing cannot be performed, clearly state the reason and what remains unverified.



14. Documentation Management

Documentation is a mandatory part of meaningful development work.

All documentation must be maintained within the repository’s docs/ directory.

Before implementing changes

Read relevant existing documentation.
Understand the current implementation.
Identify affected features and architectural components.
Review relevant technical decisions.
After implementing changes

Update existing documentation when changes affect:

Feature functionality.
Business rules.
API contracts.
Architecture.
Services.
Data access.
Database structures.
Integrations.
Configuration.
Validation.
Error handling.
Logging.
Security.
Testing.
Documentation organisation

Use the existing documentation structure.

Where applicable:

docs/architecture/ — architecture and system design.
docs/features/ — feature-level documentation.
docs/technical-decisions/ — important technical decisions and rationale.
docs/development/ — development standards and guidelines.
docs/progress/ — current implementation status and outstanding work.
Documentation rules

Update existing documentation before creating new documents.
Avoid unnecessary duplicate documents.
Documentation must accurately reflect the implemented code.
Do not document unimplemented functionality as completed.
Keep documentation clear, concise, and useful for future development sessions.
Documentation must be updated as part of task completion, not as a separate optional activity.


15. Git and Change Management

Respect the current Git branch.
Review Git status before making changes.
Do not overwrite unrelated user modifications.
Do not discard changes that you did not create.
Do not switch branches without authorisation.
Do not reset, rebase, force-push, or amend commits without explicit authorisation.
Keep modifications focused on the requested task.
Do not commit unless explicitly requested.
Review the final diff before reporting completion.


16. Development Workflow

For every development task, follow these steps:

Step 1 — Understand

Understand the requirement, expected behaviour, acceptance criteria, and constraints.

Step 2 — Inspect

Inspect the existing code, architecture, dependencies, documentation, and tests.

Step 3 — Plan

Identify affected components, proposed changes, dependencies, risks, and testing requirements.

Step 4 — Implement

Implement the solution using the existing architecture and engineering principles.

Step 5 — Validate

Run relevant tests, build checks, and validation.

Step 6 — Document

Update the relevant feature, architecture, technical decision, and progress documentation.

Step 7 — Review

Review the code changes, ensure no unrelated modifications have been introduced, and identify potential regressions.

Step 8 — Report

Provide a clear summary of the implementation, validation results, documentation updates, and remaining work.



17. Definition of Done

A task is complete only when:

Requirements and acceptance criteria are understood.
Implementation is completed.
Existing architectural conventions are respected.
Code is maintainable and reusable where appropriate.
Relevant tests are created or updated.
Appropriate validation has been performed.
Documentation is updated.
Changes have been reviewed.
Outstanding risks and limitations are identified.
The final response must clearly communicate:

Implementation summary.
Files changed.
Tests executed and results.
Documentation updated.
Outstanding issues.
Recommended next steps.
Never report functionality as implemented, tested, or validated unless the relevant work has actually been completed and verified.