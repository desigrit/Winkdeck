// Optional artwork rebuild. The application build uses the checked-in outputs.
// Run from the repository root with Node.js and sharp 0.35.5 available.
const fs = require("node:fs");
const sharp = require("sharp");
const read = suffix => fs.readFileSync("build/brand/Winkdeck" + suffix + ".svg", "utf8");
const mark = read(""), tray = read("-tray"), word = read("-wordmark");
const sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
const png = (svg, size) => sharp(Buffer.from(svg.replace(/width="\d+" height="\d+"/,
    'width="' + size * 4 + '" height="' + size * 4 + '"'))).resize(size).png().toBuffer();

async function generate() {
    const directory = Buffer.alloc(6 + 16 * sizes.length);
    directory.writeUInt16LE(1, 2);
    directory.writeUInt16LE(sizes.length, 4);
    const frames = [directory];
    let offset = directory.length;
    for (const [index, size] of sizes.entries()) {
        const bytes = await png(size <= 24 ? tray : mark, size);
        const p = 6 + index * 16;
        directory[p] = directory[p + 1] = size % 256;
        directory.writeUInt16LE(1, p + 4);
        directory.writeUInt16LE(32, p + 6);
        directory.writeUInt32LE(bytes.length, p + 8);
        directory.writeUInt32LE(offset, p + 12);
        offset += bytes.length;
        frames.push(bytes);
    }
    fs.writeFileSync("src/HQ/Winkdeck.ico", Buffer.concat(frames));
    // Settings animates the gold eye independently of the printed face.
    const face = mark.replace(/<rect class="wink"[^>]+\/>/, "");
    if (face === mark) throw Error("Missing animated eye");
    fs.writeFileSync("src/HQ/Winkdeck-face.png", await png(face, 256));

    const inside = svg => svg.trim().replace(/^<svg[^>]*>/, "").replace(/<\/svg>$/, "");
    fs.writeFileSync("docs/media/winkdeck.svg", `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 520 144" width="520" height="144" role="img" aria-label="Winkdeck">
  <style>
    .name { color: #22242a }
    @media(prefers-color-scheme:dark) { .name { color: #f8f9fa } }
    @media(prefers-reduced-motion:no-preference) {
      .wink { transform-origin: 42px 64px; animation: wink 266ms ease-in-out 500ms }
      @keyframes wink { 50% { transform: scale(1.55,.22) } }
    }
  </style>
  <g transform="translate(6 8)">${inside(mark)}</g>
  <g class="name" transform="translate(156 40)">${inside(word)}</g>
</svg>
`);
}
generate().catch(error => { console.error(error); process.exitCode = 1; });
