// The page around the display. The display itself is the firmware's own code, see emulator.cpp.

const WIDTH = 320, HEIGHT = 240;
const LONGEST_LINK = 2000;  // Far more than the display writes. The text goes through a small stack.

const element = (id) => document.getElementById(id);
const canvas = element('display'), copy = element('copy'), address = element('address');
const scenes = document.querySelectorAll('[data-scene]'), looks = document.querySelectorAll('[data-look]');
const sliders = document.querySelectorAll('[data-slider]');

async function load() {
  const { default: createDisplay } = await import('./display.mjs');
  const module = await createDisplay();
  const emu = (name, returns, ...takes) => module.cwrap('emu_' + name, returns, takes);
  const pixels = emu('pixels', 'number');
  return {
    open: emu('open', null, 'string'),
    start: emu('start', null, 'number'),
    advance: emu('advance', 'boolean', 'number'),
    tap: emu('tap', null, 'number', 'number'),
    setLook: emu('look', null, 'number'),
    setSlider: emu('slider', null, 'number', 'number'),
    look: emu('get_look', 'number'),
    scene: emu('get_scene', 'number'),
    slider: emu('get_slider', 'number', 'number'),
    dark: emu('dark', 'boolean'),
    asleep: emu('asleep', 'boolean'),
    brightness: emu('brightness', 'number'),
    link: emu('link', 'string'),
    // Made anew each time, because the memory of the module can be replaced.
    picture: () => new ImageData(new Uint8ClampedArray(module.HEAPU8.buffer, pixels(), WIDTH * HEIGHT * 4), WIDTH, HEIGHT),
  };
}

// As large as the window allows, up to about three times. One pixel of the display always
// covers whole pixels of the screen, also when Windows enlarges everything by 125%.
// Below 800 px the style sheet takes the full width instead. The other sizes come from there.
function fit() {
  const density = window.devicePixelRatio;
  const beside = window.matchMedia('(min-width: 1040px)').matches;
  const width = document.documentElement.clientWidth - 2 * 24 - 2 * 10 - (beside ? 36 + 264 : 0);
  const height = window.innerHeight - 116;  // Below the title and the scenes. The rim may leave the window.
  const largest = Math.floor(Math.min(width / WIDTH, height / HEIGHT) * density);
  const steps = Math.max(1, Math.floor(2 * density), Math.min(largest, Math.round(3 * density)));
  document.documentElement.style.setProperty('--display', `${steps * WIDTH / density}px`);
}

function run(display) {
  const context = canvas.getContext('2d', { alpha: false });
  const openAddress = () => display.open(location.hash.slice(1, LONGEST_LINK));

  // Calls show only when the value is a new one.
  const shown = new Map();
  function update(name, value, show) {
    if (shown.get(name) === value) return;
    shown.set(name, value);
    show(value);
  }

  // The display decides, also after a tap on its own settings, and the controls follow.
  function showState() {
    update('scene', display.scene(), (scene) => {
      for (const button of scenes) button.setAttribute('aria-pressed', Number(button.dataset.scene) === scene);
      element('sliders').disabled = scene === 5;  // PC off: no data arrives.
    });
    update('look', display.look(), (look) => {
      for (const button of looks) button.setAttribute('aria-pressed', Number(button.dataset.look) === look);
    });
    for (const slider of sliders) {
      update(slider.id, display.slider(Number(slider.dataset.slider)), (value) => {
        // While somebody moves it, it has this value already.
        if (Number(slider.value) !== value) slider.value = value;
        const text = Math.round(value) + slider.dataset.unit;
        slider.style.setProperty('--at', `${value}%`);
        slider.setAttribute('aria-valuetext', text);
        slider.parentElement.querySelector('.value').textContent = text;
      });
    }
    const dark = display.dark();
    update('light', dark ? 0 : display.brightness(), (light) => { canvas.style.opacity = light; });
    update('status', !dark ? '' : display.asleep() ? 'The display sleeps on its schedule. Choose a scene to wake it.'
      : 'The display is off. Click it to wake it.', (text) => { element('status').textContent = text; });
  }

  let last;
  function frame(now) {
    try {
      paint(now);
      requestAnimationFrame(frame);
    } catch (error) {
      giveUp(error);
    }
  }
  function paint(now) {
    if (last === undefined) last = now;
    const passed = Math.floor(now - last);  // Whole milliseconds. The rest counts in the next frame.
    last += passed;
    if (display.advance(passed)) context.putImageData(display.picture(), 0, 0);
    showState();
  }

  // A mouse or pen counts when it goes down, as on the board. A finger may be about to scroll the
  // page, so it counts when it is lifted, at the place where it went down. When the browser starts
  // to scroll or zoom, it sends pointercancel instead.
  let finger = null;
  canvas.addEventListener('pointerdown', (event) => {
    finger = null;  // Two fingers are no tap.
    if (!event.isPrimary || event.button !== 0) return;
    const box = canvas.getBoundingClientRect();
    const place = (at, size, pixels) => Math.min(pixels - 1, Math.max(0, Math.floor(at / size * pixels)));
    const x = place(event.clientX - box.left, box.width, WIDTH), y = place(event.clientY - box.top, box.height, HEIGHT);
    if (event.pointerType === 'touch') finger = { id: event.pointerId, x, y };
    else display.tap(x, y);
  });
  canvas.addEventListener('pointerup', (event) => {
    if (!finger || event.pointerId !== finger.id) return;
    const { x, y } = finger;
    finger = null;
    display.tap(x, y);
  });
  canvas.addEventListener('pointercancel', () => { finger = null; });
  for (const button of scenes) button.addEventListener('click', () => display.start(Number(button.dataset.scene)));
  for (const button of looks) button.addEventListener('click', () => display.setLook(Number(button.dataset.look)));
  for (const slider of sliders) {
    slider.addEventListener('input', () => display.setSlider(Number(slider.dataset.slider), Number(slider.value)));
  }

  let copied;
  function showCopied(yes) {
    copy.textContent = yes ? 'Copied' : 'Copy link';
    element('copied').textContent = yes ? 'Copied' : '';  // For screen readers. Only this change is read out.
  }
  copy.addEventListener('click', async () => {
    const link = `${location.href.split('#')[0]}#${display.link()}`;
    try {
      await navigator.clipboard.writeText(link);
      address.hidden = true;
      showCopied(true);
      clearTimeout(copied);
      copied = setTimeout(showCopied, 2000, false);
    } catch {
      address.value = link;
      address.hidden = false;
      address.focus();
      address.select();
    }
  });

  window.addEventListener('hashchange', openAddress);
  openAddress();
  requestAnimationFrame(frame);
}

function giveUp(error) {
  console.error(error);
  element('app').hidden = true;
  element('fallback').style.animation = 'none';  // At once, without the pause of the style sheet.
  element('fallback').hidden = false;
}

fit();
window.addEventListener('resize', fit);
element('fallback').hidden = true;
element('app').hidden = false;
load().then(run).catch(giveUp);
