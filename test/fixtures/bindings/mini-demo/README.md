# C# generated from the generator's mini demo

The Daml package of [canton-dotnet-sdk-mini-demo](https://github.com/peacefulstudio/canton-dotnet-sdk-mini-demo),
vendored in `third_party/canton-dotnet-sdk-mini-demo/daml`: two templates that implement the Splice token standard
interfaces, built against the Splice DARs it carries. `csharp/` is what the pinned generator writes for it, byte for byte,
without the generation manifest.

Upstream used to commit these bindings and the tests compared against that copy; it stopped when it moved to build-time
generation, so the baseline is recorded here instead. It guards against generator drift, not against upstream.

| What | Version |
|---|---|
| Daml SDK | 3.8.0 (the copy's `daml.yaml` is moved from upstream's 3.5.2) |
| Generator | `oci://ghcr.io/peacefulstudio/dpm-codegen-cs:0.8.3@sha256:7fa067436c61647f999ea45f08f1ca72d89d3de50a54cf6116ab306249947533` |
| Main package ID | `8d8150a4cc23139f4bb8e55d4086c8a7c7ba65070749329873c2baf228c83720` |

Used by `RealGenerationUpdateTests` and `DamlTasksOnHostsTests` (`test/Equilibrium.Daml.Build.Tests`), which hold the
generator to it, and by the binding index tests (`test/Equilibrium.Daml.VisualStudio.Roslyn.Tests`), which compile it
without the Splice packages and still find its templates and choices. Regenerate it together with the other binding
fixtures:

```powershell
pwsh test/fixtures/bindings/regenerate.ps1
```
