// Runs the finished page's WebAssembly once without a browser. CI calls it after the build.

import assert from 'node:assert/strict';
import createDisplay from '../build/site/display.mjs';

const SCENES = 6, LOOKS = 3, SIZE = 320 * 240 * 4;

const module = await createDisplay();
const emu = (name, returns, ...takes) => module.cwrap('emu_' + name, returns, takes);
const start = emu('start', null, 'number'), setLook = emu('look', null, 'number');
const advance = emu('advance', 'boolean', 'number'), pixels = emu('pixels', 'number');
const getScene = emu('get_scene', 'number'), getLook = emu('get_look', 'number');
const link = emu('link', 'string'), open = emu('open', null, 'string');

for (let scene = 0; scene < SCENES; scene++) {
  for (let look = 0; look < LOOKS; look++) {
    const name = `scene ${scene}, look ${look}`;
    start(scene);
    setLook(look);
    let changes = 0;
    for (let i = 0; i < 125; i++) changes += advance(16);
    assert(changes > 0, `${name}: nothing was painted`);

    const picture = module.HEAPU8.slice(pixels(), pixels() + SIZE);
    assert.equal(picture.length, SIZE, name);
    const colours = new Set();
    for (let i = 0; i < SIZE; i += 4) {
      assert.equal(picture[i + 3], 255, `${name}: alpha of pixel ${i / 4}`);
      colours.add(picture[i] << 16 | picture[i + 1] << 8 | picture[i + 2]);
    }
    assert(colours.size >= 5, `${name}: only ${colours.size} colours`);

    const address = link();
    start((scene + 1) % SCENES);
    setLook((look + 1) % LOOKS);
    open(address);
    assert.deepEqual([getScene(), getLook()], [scene, look], `${name}: #${address}`);
    console.log(`ok ${name}: ${colours.size} colours, #${address}`);
  }
}
