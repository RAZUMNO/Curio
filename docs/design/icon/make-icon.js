// Builds src/Curio.App/Assets/curio.ico from the two drawings beside this file:  node docs/design/icon/make-icon.js
// The .ico is committed, so that building the app needs no node. With a folder as argument it also saves each size as a
// PNG there, to look at them.
const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');

const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
const small = 24;   // up to here the simpler drawing

// Windows reads PNG entries; older shell code wants the small ones as bitmaps: a header whose height counts colours and
// mask, the colours bottom up as BGRA, then one bit per pixel that says "transparent", each row padded to 4 bytes.
function bitmap(size, rgba) {
  const maskRow = Math.ceil(size / 32) * 4;
  const out = Buffer.alloc(40 + size * size * 4 + maskRow * size);
  out.writeUInt32LE(40, 0);
  out.writeInt32LE(size, 4);
  out.writeInt32LE(size * 2, 8);
  out.writeUInt16LE(1, 12);
  out.writeUInt16LE(32, 14);
  out.writeUInt32LE(size * size * 4 + maskRow * size, 20);
  for (let y = 0; y < size; y++) {
    const row = size - 1 - y;
    for (let x = 0; x < size; x++) {
      const from = (y * size + x) * 4;
      const to = 40 + (row * size + x) * 4;
      out[to] = rgba[from + 2];
      out[to + 1] = rgba[from + 1];
      out[to + 2] = rgba[from];
      out[to + 3] = rgba[from + 3];
      if (rgba[from + 3] < 128) out[40 + size * size * 4 + row * maskRow + (x >> 3)] |= 0x80 >> (x % 8);
    }
  }
  return out;
}

function icon(images) {
  const head = Buffer.alloc(6 + 16 * images.length);
  head.writeUInt16LE(1, 2);
  head.writeUInt16LE(images.length, 4);
  let offset = head.length;
  images.forEach(({ size, data }, i) => {
    const at = 6 + 16 * i;
    head[at] = size % 256;
    head[at + 1] = size % 256;
    head.writeUInt16LE(1, at + 4);
    head.writeUInt16LE(32, at + 6);
    head.writeUInt32LE(data.length, at + 8);
    head.writeUInt32LE(offset, at + 12);
    offset += data.length;
  });
  return Buffer.concat([head, ...images.map((image) => image.data)]);
}

(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage();
  const images = [];
  for (const size of sizes) {
    const svg = fs.readFileSync(path.join(__dirname, size <= small ? 'curio-small.svg' : 'curio.svg'), 'utf8');
    const drawn = await page.evaluate(async ([svg, size]) => {
      const image = new Image(size, size);
      image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg.replace('<svg ', `<svg width="${size}" height="${size}" `));
      await image.decode();
      const canvas = document.createElement('canvas');
      canvas.width = canvas.height = size;
      const context = canvas.getContext('2d');
      context.drawImage(image, 0, 0, size, size);
      return { rgba: Array.from(context.getImageData(0, 0, size, size).data), png: canvas.toDataURL('image/png').split(',')[1] };
    }, [svg, size]);
    const png = Buffer.from(drawn.png, 'base64');
    if (process.argv[2]) fs.writeFileSync(path.join(process.argv[2], `curio-${size}.png`), png);
    images.push({ size, data: size >= 128 ? png : bitmap(size, drawn.rgba) });
  }
  await browser.close();
  fs.writeFileSync(path.join(__dirname, '../../../src/Curio.App/Assets/curio.ico'), icon(images));
})();
