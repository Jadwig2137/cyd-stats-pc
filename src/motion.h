#pragma once

#include "ui_state.h"

// Turns jumps between two states of the screen into short movements. It works on time,
// not on frames, so a slow frame makes a movement coarser but never longer.
class Motion {
 public:
  static constexpr uint32_t kFrameMs = 33;

  // Call for every painted screen, right after its state was collected.
  void apply(UiState &s, uint32_t now, bool enabled) {
    // After a pause, such as a sleeping display, old values are no starting point.
    if (!enabled || (started_ && now - now_ > kPauseMs)) *this = Motion();
    if (!enabled) return;
    const uint32_t passed = started_ ? now - now_ : 0;
    now_ = now;
    moving_ = others_ = false;
    readings(s);
    selection(s);
    fills(s);
    lyrics(s);
    media(s);
    spectrum(s, passed);
    banner(s);
    if (pressed_.running()) {
      s.pressedButton = button_;
      s.press = left(pressed_, 350);
    }
    started_ = true;
  }

  // False once the last applied state was at rest.
  bool moving() const { return moving_; }
  // Nothing but the lyric lines moves, if anything does.
  bool onlyLines() const { return !others_; }

  void press(uint8_t button, uint32_t now) {
    button_ = button;
    pressed_.start(now);
    moving_ = others_ = true;
  }

 private:
  static constexpr uint32_t kPauseMs = 2500, kValueMs = 700, kSlideMs = 260, kStageMs = 400, kGlideMs = 450;

  // Runs from 1 down to 0, fast at first.
  struct Fade {
    uint32_t at = 0;
    bool on = false;
    void start(uint32_t now) { at = now; on = true; }
    bool running() const { return on; }
  };
  float left(Fade &fade, uint32_t length) {
    if (!fade.on) return 0;
    const uint32_t age = now_ - fade.at;  // Unsigned: survives millis() overflow.
    if (age >= length) {
      fade.on = false;
      return 0;
    }
    moving_ = true;
    if (&fade != &glide_ && &fade != &line_) others_ = true;
    const float rest = 1 - (float)age / length;
    return rest * rest * rest;
  }

  // Follows a value that changes in steps.
  struct Glide {
    float from = NAN, to = NAN;
    Fade fade;
  };
  float follow(Glide &glide, float target, uint32_t length) {
    if (isnan(target) || isnan(glide.to)) {
      glide.fade.on = false;
      return glide.to = target;
    }
    const float rest = left(glide.fade, length);
    const float shown = rest > 0 ? glide.to + (glide.from - glide.to) * rest : glide.to;
    if (target != glide.to) {
      glide.from = shown;
      glide.to = target;
      glide.fade.start(now_);
      moving_ = others_ = true;
    }
    return shown;
  }

  void readings(UiState &s) {
    float *values[] = {&s.cpu, &s.cpuTemp, &s.gpu, &s.gpuTemp, &s.memory, &s.down, &s.up, &s.read, &s.write};
    if (s.screen != Screen::Home || s.link != Link::Live) {
      for (Glide &glide : readings_) glide = Glide();
      return;
    }
    for (int i = 0; i < 9; i++) *values[i] = follow(readings_[i], *values[i], kValueMs);
    const float vram = s.vram();
    if (!isnan(vram)) s.vramLag = follow(readings_[9], vram, kValueMs) - vram;
  }

  void selection(UiState &s) {
    s.screenLag = follow(tab_, (float)s.screen, kSlideMs) - (float)s.screen;
    if (s.screen != Screen::Settings) {
      section_ = Glide();
      settingsKey_ = -1;
      return;
    }
    s.sectionLag = follow(section_, s.section, kSlideMs) - s.section;
    const bool same = settingsKey_ == s.section;
    settingsKey_ = s.section;
    for (int i = 0; i < UiState::kMaxSettings; i++) {
      Setting &setting = s.settings[i];
      if (!same || i >= s.settingCount || setting.kind != SettingKind::Toggle) toggles_[i] = Glide();
      if (i >= s.settingCount || setting.kind != SettingKind::Toggle) continue;
      setting.lag = fabsf(follow(toggles_[i], setting.on, kSlideMs) - setting.on);
    }
  }

  // Bars and rings fill up when their page opens.
  void fills(UiState &s) {
    const bool plugin = s.screen == Screen::Plugins && s.page;
    uint32_t key = (uint32_t)s.screen | (uint32_t)s.look << 4 | (uint32_t)s.layout << 8 | (uint32_t)(s.link == Link::Waiting) << 12;
    if (plugin) key ^= hash(s.page->id) << 13;
    const bool changed = started_ && key != fillKey_;
    fillKey_ = key;
    if (changed && (plugin || (s.screen == Screen::Home && s.link == Link::Live))) filling_.start(now_);
    else if (changed) filling_.on = false;
    s.empty = left(filling_, kValueMs);
    for (int i = 0; i < PluginPage::kMaxRows; i++) {
      const bool bar = plugin && i < s.page->rowCount && s.page->rows[i].type == PluginRowType::Progress;
      if (changed || !bar) rows_[i] = Glide();
      if (bar) s.rowLag[i] = follow(rows_[i], s.page->rows[i].percent, kValueMs) - s.page->rows[i].percent;
    }
  }

  void media(UiState &s) {
    const uint32_t track = hash(s.artist, hash(s.title));
    const bool visible = s.screen == Screen::Media || (s.screen == Screen::Home && s.layout == Layout::Media);
    const float part = s.part();
    if (visible && mediaSeen_) {
      if (track != track_) titles_.start(now_);
      if (s.cover && (!coverSeen_ || s.coverVersion != coverVersion_)) coverFade_.start(now_);
      if (s.accent != accent_) {
        accentFrom_ = accentShown_;
        accentFade_.start(now_);
      }
      // Playing moves the bar by itself. Only a jump needs help.
      if (fabsf(part - part_) > 0.02f) {
        partJump_ = part_ + partShift_ - part;
        jump_.start(now_);
      }
    } else titles_.on = coverFade_.on = accentFade_.on = jump_.on = false;
    s.titleLag = left(titles_, 350);
    s.coverFade = left(coverFade_, 500);
    const float blend = left(accentFade_, 500);
    accent_ = s.accent;
    if (blend > 0 && accentFrom_ && s.accent) s.accent = mix(s.accent, accentFrom_, (uint32_t)(blend * 32));
    accentShown_ = s.accent;
    s.partLag = partShift_ = partJump_ * left(jump_, 500);
    mediaSeen_ = visible;
    track_ = track;
    coverSeen_ = s.cover;
    coverVersion_ = s.coverVersion;
    part_ = part;
  }

  void lyrics(UiState &s) {
    const bool visible = s.screen == Screen::Media && s.lyricsView;
    // A picture that arrives late comes in like a new line.
    const uint32_t line = hash(s.currentLine) ^ (s.currentPicture ? 1 : 0);
    // The stage has no lines that could move.
    if (!visible || s.stage != Stage::None) line_.on = false;
    else if (lyricsSeen_ && line != lineKey_) line_.start(now_);
    s.lineLag = left(line_, 380);
    // The lines glide only when the song moves on by one line: the next line becomes the current one,
    // and the current one the previous one. Everything else, such as a seek, moves as above.
    const uint32_t previous = hash(s.previousLine), current = hash(s.currentLine), next = hash(s.nextLine);
    const uint32_t song = hash(s.artist, hash(s.title));
    const bool moved = previous != previous_ || current != current_;
    if (!visible || s.stage != Stage::None || s.lyricsMessage) glide_.on = false;
    else if (moved && lyricsSeen_ && stage_ == Stage::None && !message_ && song == song_ && current == next_ && previous == current_) glide_.start(now_);
    else if (line != lineKey_) glide_.on = false;
    s.lineGlide = left(glide_, kGlideMs);
    previous_ = previous;
    current_ = current;
    next_ = next;
    song_ = song;
    message_ = s.lyricsMessage;
    if (!visible) stageFade_.on = false;
    else if (lyricsSeen_ && s.stage != stage_) {
      fromStage_ = stage_;
      stageFade_.start(now_);
      // The large cover comes and goes like the cover of a new track.
      if (s.stage == Stage::Cover || stage_ == Stage::Cover) {
        titles_.start(now_);
        if (s.cover) coverFade_.start(now_);
      }
    }
    s.stageLag = left(stageFade_, kStageMs);
    s.fromStage = fromStage_;
    lyricsSeen_ = visible;
    lineKey_ = line;
    stage_ = s.stage;
  }

  // Quick to rise and slower to fall, like the needle of a level meter.
  void spectrum(UiState &s, uint32_t passed) {
    const float rise = 1 - expf(-(float)passed / 25), fall = 1 - expf(-(float)passed / 110);
    const bool visible = s.screen == Screen::Media && s.lyricsView;
    for (int i = 0; i < 32; i++) {
      if (!visible) levels_[i] = s.spectrum[i];
      else levels_[i] += (s.spectrum[i] - levels_[i]) * (s.spectrum[i] > levels_[i] ? rise : fall);
      s.spectrum[i] = (uint8_t)(levels_[i] + 0.5f);
    }
  }

  void banner(UiState &s) {
    const bool shown = s.banner;
    if (started_ && s.screen == bannerScreen_) {
      if (shown != bannerSeen_) banner_.start(now_);
    } else banner_.on = false;
    bannerSeen_ = shown;
    bannerScreen_ = s.screen;
    if (shown) alert_ = *s.banner;
    const float rest = left(banner_, kSlideMs);
    s.bannerLag = shown ? rest : rest > 0 ? 1 - rest : 0;
    if (!shown && rest > 0) s.leavingBanner = &alert_;
  }

  static uint32_t hash(const char *text, uint32_t value = 2166136261u) {
    for (; *text; text++) value = (value ^ (uint8_t)*text) * 16777619u;
    return value;
  }

  Glide readings_[10], tab_, section_, toggles_[UiState::kMaxSettings], rows_[PluginPage::kMaxRows];
  Fade filling_, titles_, coverFade_, accentFade_, jump_, line_, glide_, stageFade_, banner_, pressed_;
  float levels_[32] = {};
  float part_ = 0, partJump_ = 0, partShift_ = 0;
  uint32_t now_ = 0, fillKey_ = 0, track_ = 0, coverVersion_ = 0, lineKey_ = 0;
  uint32_t previous_ = 0, current_ = 0, next_ = 0, song_ = 0;
  uint16_t accent_ = 0, accentFrom_ = 0, accentShown_ = 0;
  int8_t settingsKey_ = -1;
  uint8_t button_ = 0;
  Screen bannerScreen_ = Screen::Home;
  Stage stage_ = Stage::None, fromStage_ = Stage::None;
  bool started_ = false, moving_ = false, others_ = false, mediaSeen_ = false, coverSeen_ = false, lyricsSeen_ = false, bannerSeen_ = false, message_ = false;
  PluginAlert alert_{};
};
