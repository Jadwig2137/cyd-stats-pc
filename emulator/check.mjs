// Runs the finished page's WebAssembly once without a browser. CI calls it after the build.

import assert from 'node:assert/strict';
import createDisplay from '../build/site/display.mjs';

// The numbers of the enums Scene, Look and Slider.
const DESKTOP = 0, OFF = 5, LOCKED = 6, SCENES = 7;
const LEVELS = 2, LOOKS = 3;
const CPU = 0;
const WIDTH = 320, SIZE = WIDTH * 240 * 4;

const module = await createDisplay();
const emu = (name, returns, ...takes) => module.cwrap('emu_' + name, returns, takes);
const open = emu('open', null, 'string'), link = emu('link', 'string');
const start = emu('start', null, 'number'), getScene = emu('get_scene', 'number');
const setLook = emu('look', null, 'number'), getLook = emu('get_look', 'number');
const setSlider = emu('slider', null, 'number', 'number'), getSlider = emu('get_slider', 'number', 'number');
const advance = emu('advance', 'boolean', 'number'), pixels = emu('pixels', 'number');
const tap = emu('tap', null, 'number', 'number');
const dark = emu('dark', 'boolean'), asleep = emu('asleep', 'boolean'), brightness = emu('brightness', 'number');

// Returns how often the picture changed.
function run(ms) {
  let changes = 0;
  for (; ms > 0; ms -= 16) changes += advance(16);
  return changes;
}
const picture = () => Buffer.from(module.HEAPU8.slice(pixels(), pixels() + SIZE));

for (let scene = 0; scene < SCENES; scene++) {
  const pictures = [];
  for (let look = 0; look < LOOKS; look++) {
    const name = `scene ${scene}, look ${look}`;
    start(scene);
    setLook(look);
    assert(run(2000) > 0, `${name}: nothing was painted`);

    const shown = picture();
    assert.equal(shown.length, SIZE, name);
    const colours = new Set();
    for (let i = 0; i < SIZE; i += 4) {
      assert.equal(shown[i + 3], 255, `${name}: alpha of pixel ${i / 4}`);
      colours.add(shown[i] << 16 | shown[i + 1] << 8 | shown[i + 2]);
    }
    assert(colours.size >= 5, `${name}: only ${colours.size} colours`);
    for (const other of pictures) assert(!shown.equals(other), `${name}: looks like another look`);
    pictures.push(shown);

    const address = link();
    start((scene + 1) % SCENES);
    setLook((look + 1) % LOOKS);
    open(address);
    assert.deepEqual([getScene(), getLook()], [scene, look], `${name}: #${address}`);
    console.log(`ok ${name}: ${colours.size} colours, #${address}`);
  }
}

// The mark of the open tab in Levels is #FFD84A, rounded to the colours of the panel.
start(DESKTOP);
setLook(LEVELS);
run(1000);
const mark = (40 * WIDTH + 2) * 4;
assert.deepEqual([...picture().subarray(mark, mark + 4)], [255, 218, 74, 255], 'red, green and blue');

tap(20, 99);  // The second tab.
assert.match(link(), /page=plugins/, 'a tap opens a page');

const before = getSlider(CPU);
setSlider(CPU, 95);
assert.notEqual(before, 95);
assert.equal(getSlider(CPU), 95);
assert.match(link(), /cpu=95/);

assert.equal(brightness(), 1);
open('scene=desktop&brightness=20');
assert(Math.abs(brightness() - 0.45) < 0.001, `brightness ${brightness()}`);

start(OFF);
assert(!dark(), 'PC off starts with the light on');
run(11000);
assert(dark() && !asleep(), 'and goes dark');
tap(160, 120);
assert(!dark(), 'a tap wakes it');

start(LOCKED);
run(1000);
const clock = picture();
assert.match(link(), /^scene=locked&t=\d+&page=home/);
assert.doesNotMatch(link(), /clock=/);
tap(160, 120);
run(100);
assert(!picture().equals(clock), 'a tap shows the page under the clock');
const under = link();
assert.match(under, /&clock=hidden$/);
run(31000);
assert.doesNotMatch(link(), /clock=/, 'the clock comes back');
open(under);
assert.equal(link(), under);

open('scene=desktop&sleep=1&sleep-from=14:00&sleep-to=15:00');
run(200);
assert(dark() && asleep(), 'the schedule covers 14:32');
console.log('ok colours, tap, slider, brightness, dark, clock and asleep');
