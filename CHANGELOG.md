# Changelog

All notable changes to FT Effects are documented here.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this package uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.1] - 2026-12-10

### Fixed

- Eye movement now shows in the preview. VRChat rotates the eye bones itself from eye tracking, not through the FX
  animator, so the preview now turns the eyes between the avatar descriptor's Eye Look poses (Straight, Left, Right,
  Up, Down) from `EyeLeftX`, `EyeRightX` and `EyeY`. It uses the smoothed values when the face tracking template
  provides them. Only the preview changes; the build output is the same.

## [0.1.0] - 2026-12-10

First release.

### Added

- **FT Effects** component (`Add Component → FT Effects → FT Effects`) for an empty GameObject inside the avatar.
  It holds a list of effects, plus the master toggle and lip / eye tracking active parameters.
- Three effect modes:
  - **Gate**: plays a clip while all conditions hold. Each condition is Above/Below a threshold with a softness ramp.
  - **Blend**: blends between clips along one parameter. An empty point means the rest pose.
  - **Stateful**: an On/Off state for looping animations, with fade in, fade out and hysteresis.
- Per-effect requirements: lip tracking and/or eye tracking active, plus the master toggle (on by default).
- Off clips are generated from the avatar's resting values; each effect can override its off clip.
- Build: an NDMF pass generates the FX layers with Animator As Code and merges them with Modular Avatar.
  Effects that animate the same bones combine correctly (additive layers over a rest pose).
- Edit-mode preview (AnimationMode) that runs the same controller the build generates, and restores the avatar when
  it stops. It includes:
  - sliders for every parameter in use, and per-effect sliders
  - a **Trigger** slider per effect that moves its conditions to their triggered values
  - Master / Lip / Eye toggles, and a live weight or state readout per effect
- The preview runs the avatar's VRCFT face tracking animator under the effects, so the face blendshapes move too.
  It works with any template using `FT/v2/*` parameters, found automatically from the avatar's Merge Animators or set
  by hand, and uses the template's own smoothing and default values.
- The preview detaches the humanoid Avatar while running, so the body doesn't snap into the "muscle zero" pose.
- Parameter fields have a dropdown of smoothed VRCFT v2 parameters (`OSCm/Proxy/FT/v2/*`), with the raw names in a
  submenu. The inspector warns when an effect uses a raw `FT/v2/*` parameter, which is often not network synced.

[Unreleased]: https://github.com/Gosha/FTEffects/compare/0.1.1...HEAD
[0.1.1]: https://github.com/Gosha/FTEffects/compare/0.1.0...0.1.1
[0.1.0]: https://github.com/Gosha/FTEffects/releases/tag/0.1.0
