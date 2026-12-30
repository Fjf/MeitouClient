using Meitou.MobilePack;

if (args.Length == 0) return Usage();

var options = Options.Parse(args);
if (options is null) return 2;

return options.VerifyDirectory is not null ? Verifier.Run(options) : Baker.Run(options);

static int Usage()
{
    Console.Error.WriteLine("""
        meitou-mobilepack [--install <path>] [--out <path>] [--max-size 1024] [--dry-run] [--only <data-relative prefix>]... [--jobs n]
                           Bake the install's desktop art into a phone-sized loose-file mod at <out>\mods\MeitouMobilePack (the same
                           relative paths as under data\, names kept exactly), with BAKE-REPORT.md beside it: per-category counts, source
                           vs baked bytes, skipped and failed files, and the projected phone install size.
                           DDS files bigger than --max-size are halved to it (mip-step filtering, power-of-two sides stay power-of-two),
                           re-encoded to BC1/BC3/BC4/BC5 (no BC7 encoder exists in the repo: BC7 sources fall to BC1/BC3), and written
                           with the full mip chain to 1x1 the engine's GPU pass-through requires. Already-phone-friendly files, meshes,
                           scripts, audio, editor, locale and icons stay in the base install; the install is never written to.
        meitou-mobilepack --verify <baked mod folder> [--install <path>] [--decode-checks n]
                           Reopen the baked .dds with the repo's reader and check the pass-through contract (BCn, single 2D image, full
                           chain to 1x1) and, against the install, that every file kept the format family the bake promised; a few are
                           decoded end to end. Prints PASS/FAIL.
        """);
    return 2;
}
