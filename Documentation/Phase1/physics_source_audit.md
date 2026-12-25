# Phase 1 — Physics & Source Audit

- **Scope:** every `.cpp`/`.h` under `src/`, grepped for ball movement, velocity, radius/mass, collisions, cushions, friction, spin, pockets, and stopping conditions.
- **Method:** read-only. Values below are quoted from the code; nothing is inferred or "filled in".
- **Headline finding:** the repository contains a **complete, working physics/prediction engine**, but it is **driven by game memory, not by images**. It reads live velocity and spin out of the game process and integrates them forward. It contains no vision code and cannot consume a screenshot.

## 1. Where the physics lives

| Concern | File / symbol | Status |
|---|---|---|
| Integration step, ball & pocket counts | `src/const.h`: `gTimePerTick = 0.005`, `maxBallsCount = 16`, `maxPocketCount = 6` | **working constants** |
| Ball radius | `src/Ball.h`: `Ball::getRadius()` returns `3.800475` | **working, hardcoded** — comment says it mirrors `Ball::Radius` in game memory |
| Ball state/kinematics I/O | `src/Ball.cpp`: `getSpin()`, `getPosition()`, `getVelocity()`, `classification()`, `isOnTable()` | **working** — all are `ReadProcessMemory` wrappers |
| Ball list enumeration | `src/Balls.cpp`: `init()`, `getBall(i)`, `getCount()` | **working**, walks a memory-linked array |
| Rolling/sliding friction, spin decay | `src/Prediction.cpp`: `PredictionInfo::calcVelocity()` | **working** (see §3) |
| Cushion / line bounce | `Prediction.cpp`: `PredictionInfo::calcVelocityPostCollision(angle)` | **working** (see §4) |
| Ball–ball impulse | `Prediction.cpp`: `handleBallBallCollision(Collision*)` | **working** (see §5) |
| Collision time-of-impact (sweep) | `Prediction.cpp`: `sub_1BC216C(...)` + inline quadratic test | **working**, but **reversed-engineered** (compiler-style `v4`/`v5` locals, `sub_` names) |
| Pocket detection/capture | `TableInfo::getPocketsPositions()` (6 positions from memory) + pocket loop at `Prediction.cpp:477` | **working but implicit** — see §6 |
| Table geometry | `TableInfo::getTableShape()`, `setSize()`, `getWidth()/getHeight()` | **working** — polygon read from a `std::vector<Vector2D>` in memory |
| Draw/origin mapping | `TableInfo::Position::{left,top,right,bottom}` | **working** |

## 2. What is *not* in the repository

- **No mass.** `handleBallBallCollision` treats all balls as equal-mass; no mass value, table, or per-ball mass field exists.
- **No coefficient of restitution for ball–ball.** The exchange is geometry-based (see §5), with no restitution parameter.
- **No explicit friction coefficient.** Friction appears only as bare numeric literals inside `calcVelocity()` (§3), unnamed.
- **No named cushion restitution.** Cushion response uses the literal `0.804` (§4).
- **No explicit stopping threshold.** Motion termination is `do { … } while (result == true)` over `isMovingOrSpinning()`, with an inner `do { … } while (time > 1E-11)`. There is no "speed below ε ⇒ stop" constant; a ball simply stops contributing when its velocity/spin become zero-ish.
- **No spin-transfer model at ball–ball contact beyond the exchange in §5**, no throw/masse, no spin-dependent cushion response other than the `0.804` factor and spin rotation in `calcVelocityPostCollision`.
- **No pocket radius in the physics** — pockets are consumed as point positions (§6).

## 3. `calcVelocity()` — rolling/sliding friction and spin

Structurally a standard billiard friction model with **unnamed literals**:

- Slip velocity at the contact patch: `v11 = spin.x*R - velocity.y`, `v12 = -velocity.x - spin.y*R` (R = `Ball::getRadius()`).
- Slip magnitude `v14`, and a **slip-ratio constant `0.00145772594752187`** producing `v15`.
- While `v15 > 1E-11`: friction impulse magnitude uses literal **`196.0`**; velocity updated by `v19`,`v20`; spin updated by **`2.5 * v19 / R`** and `-2.5 * v20 / R` (2.5 is the inverse of the classic 2/5 solid-sphere inertia factor).
- When slip falls below the tick (`v15 < gTimePerTick`): velocity is damped by `1 - (gTimePerTick - v15) * 10.878 / |v|` (literal **`10.878`**), and spin is then re-locked to rolling: `spin.y = -(velocity.x*v23)/R`, `spin.x = velocity.y/R`.
- Vertical spin (`spin.z`, top/back spin) decays by **`9.8 * gTimePerTick`**, clamped at zero, sign-preserving.

All of these are **magic numbers with no comment**. `196.0`, `10.878`, and `0.00145772594752187` are not documented or dimensioned anywhere.

## 4. `calcVelocityPostCollision(angle)` — cushion response

- Rotates the velocity and spin frame by the supplied `angle` (cushion normal), using `cos`/`sin` of the collision angle.
- Applies the literal **`0.804`** as a multiplicative factor: `v29 = -(v12 * 0.804)`, `v28` likewise. This is the only cushion energy-loss parameter in the codebase and is **unnamed/undocumented**.
- Also applies `v27` to `spin.z` — a spin-to-vertical-spin transfer term, again a bare literal.
- Because the function is declared `calcVelocityPostCollision(angle)` and used for `Collision::Type::Line` *and* `Type::Point`, the same routine serves both cushions and pocket-jaw/point contacts.
- Note: this is applied for `Line` collisions only when `handleCollision`'s `switch` reaches `case Line`. The *detection* of that line (which cushion, which angle) is done elsewhere in the sweep and depends on `TableInfo::getTableShape()`'s polygon from memory.

## 5. `handleBallBallCollision()` — ball–ball impulse

- Computes the relative position and relative velocity of `infoA`/`infoB`.
- The update form is `infoA->velocity = v19 - (v17 - v8)`, `infoB->velocity = v17 - (v19 - v6)` — i.e. an **equal-mass, elastic exchange along the contact normal**, with no restitution factor and no mass term.
- `firstHitBall` is memoised on the collision record for the aim-prediction path.
- Consequence for any image-based reimplementation: this is the *simplest possible* ball–ball model, and it is not validated anywhere in the repo (no unit tests, no golden traces).

## 6. Pockets

- `TableInfo::getPocketsPositions()` returns `const std::array<Vector2D, 6>&` read once (via `OneTimeAssignment`) from a pointer chain in game memory (`table + 0x284 → +0x34`), then `memcpy`'d in.
- The prediction loop iterates those 6 positions (around `Prediction.cpp:477`) to decide whether/where a predicted path exits.
- Pockets are therefore **points**, with **no radius**, no jaw geometry, and no capture physics. A ball is "potted" by a proximity/segment test, not by a pocket aperture model.
- `GUI.cpp` draws pockets with `TableInfo::getPocketRadius() * 5.0 * scale` — i.e. the drawn radius is a **display-only** multiple, not a physical parameter.

## 7. Working code vs. comment vs. assumption

| Item | Classification |
|---|---|
| `calcVelocity`, `calcVelocityPostCollision`, `handleBallBallCollision`, sweep `sub_1BC216C`, prediction loops | **working code** (compiles as part of the solution; no tests exist to prove correctness) |
| `Ball::getRadius() = 3.800475` | **working**, but a hardcoded constant duplicating a memory field |
| All literals `196.0`, `10.878`, `0.00145772594752187`, `0.804`, `2.5`, `9.8`, `1E-11` | **working code, undocumented magic numbers** — not derived or justified anywhere |
| `getPocketsPositions`, `getTableShape`, `GameManager::getState` | **working**, but depend on hardcoded offsets that the top-level README itself warns "may be outdated" |
| `Memory::getGameModuleBase()` AOB scan | **working**; the commented-out wildcard branch is dead code |
| Any physics derived from images / screenshots | **absent** |
| Table/cushion/pocket detection from images | **absent** |
| Units of distance (pixels? table units?), tick semantics, velocity units | **undocumented assumption** — `gTimePerTick = 0.005` has no stated unit |

## 8. Direct answers to the audit questions

- **Ball movement & velocity:** present, working, memory-sourced (`Ball::getVelocity` + `calcVelocity`).
- **Radius:** present, hardcoded `3.800475` (`Ball.h`).
- **Mass:** **absent** (implicitly equal for all balls).
- **Collisions (ball–ball):** present, equal-mass elastic (`handleBallBallCollision`).
- **Cushions:** present as a generic "line" collision with `0.804` restitution (`calcVelocityPostCollision`); the cushion geometry itself comes from `TableInfo::getTableShape()` in memory.
- **Friction:** present as unnamed slip/rolling constants in `calcVelocity()`.
- **Spin:** present as a `Vector3D`; `spin.z` = top/back spin with gravity decay, `spin.x/y` = side/rolling spin actively coupled to velocity.
- **Pockets:** present as 6 memory-read points with no radius or capture model.
- **Stopping conditions:** only implicit (`isMovingOrSpinning()` false, or `time > 1E-11` exhausted); no explicit threshold constant.
- **Missing physics information (not invented here):** mass, ball–ball restitution, named friction and cushion coefficients, pocket aperture/jaw geometry, spin transfer at ball–ball contact, units, and any *image-space* parameterisation (px→table mapping) — none of these exist in the repository.

## 9. Boundary for later phases

Everything in §1–§7 that touches game memory is **out of scope** for any later phase and must not be reused or modified: `Offsets.h`, `Memory.cpp/.h`, `Ball.cpp/.h`, `Balls.cpp/.h`, `GameManager.cpp/.h`, `TableInfo.cpp/.h`, `GlobalVars`, `Prediction.cpp/.h`, and the `main.cpp` auto-play thread. The physics *constants* documented above are recorded for reference only; they are not validated for use in an image-based pipeline, where no px↔table-units mapping exists.
