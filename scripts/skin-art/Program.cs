// Original art for ModIt's skins, drawn procedurally: no photos, no existing artwork, no fonts' glyph art beyond
// ordinary text. Run: dotnet run --project scripts/skin-art -- src/ModIt.UI/Skins/Backgrounds
using SkinArt;

#pragma warning disable CA1416 // Windows-only tool

var outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);
var only = args.Length > 1 ? args[1] : null;

void Run(string name, Action<string> make)
{
    if (only is null || only == name)
    {
        make(outDir);
    }
}

Run("aero", AeroArt.Make);
Run("synthwave", SynthwaveArt.Make);
Run("hacker", HackerArt.Make);
Run("kawaii", KawaiiArt.Make);
Run("scanlines", Art.SaveScanlines);
