# FT Effects

Face tracking driven effects for VRChat avatars, configured on a component instead of a hand-made animator.

![FT Effects inspector with the preview running](Documentation~/screenshot.png)

- Add **FT Effects** (`Add Component → FT Effects → FT Effects`) to an empty GameObject inside your avatar.
- Add effects. Each one has requirements (lip / eye tracking active), conditions on face tracking parameters, and clips:
  - **Gate**: on clip while all conditions hold, with a soft ramp.
  - **Blend**: blends between clips along one parameter.
  - **Stateful**: an On/Off state with fade in/out and hysteresis, for looping animations.
- Off clips are generated from the avatar's resting values, or set your own.
- **Preview** in edit mode with sliders. If the avatar merges a VRCFT face tracking animator (any template using `FT/v2/*`
  parameters), it runs too, so the face blendshapes move along with the effects.
- At build time an NDMF pass generates the FX layers with Animator As Code and merges them with Modular Avatar.

## Install

Add the VPM listing to VCC / ALCOM: `https://gosha.github.io/FTEffects/index.json`, then add **FT Effects** to your project.

Requires VRChat Avatars SDK, NDMF, Modular Avatar and Animator As Code V1 (installed automatically as dependencies).

## Releasing

1. Move the `[Unreleased]` entries in `CHANGELOG.md` under a new version heading and update the compare links.
2. Bump `version` in `package.json` and commit.
3. Tag the commit with the same version (`git tag 0.2.0 && git push --tags`).

GitHub Actions builds `gosha.ft-effects-<version>.zip`, creates the release with that version's changelog section as
its notes, and republishes the VPM listing on GitHub Pages. See [CHANGELOG.md](CHANGELOG.md) for what changed.
