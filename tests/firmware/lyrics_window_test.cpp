#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <string>

#include "lyrics_window.h"

// Not assert(): that disappears when NDEBUG is defined.
#define CHECK(condition) \
  do { \
    if (!(condition)) { \
      fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      exit(1); \
    } \
  } while (0)

static bool selects(const LyricsWindow &window, float position, int previous, int current, int next) {
  LyricsSelection shown = window.select(position);
  return shown.previous == previous && shown.current == current && shown.next == next;
}

// Every character is 10 px wide, so a 100 px line holds ten of them.
static std::string wrapped(const char *text) {
  size_t rest = 0;
  size_t length = wrapLine(text, 100, [&](size_t bytes) {
    CHECK(bytes <= strlen(text));
    int characters = 0;
    for (size_t index = 0; index < bytes; index++) characters += (text[index] & 0xC0) != 0x80;
    return characters * 10;
  }, rest);
  CHECK(length <= rest && rest <= strlen(text));
  return std::string(text, length) + "|" + (text + rest);
}

int main() {
  {
    LyricsWindow window;
    CHECK(window.count() == 0);
    CHECK(selects(window, 10, -1, -1, -1));
    CHECK(!strcmp(window.text(-1), ""));
    CHECK(!strcmp(window.text(0), ""));
  }
  {
    LyricsWindow window;
    CHECK(window.add(-1.5f, "one"));
    CHECK(window.add(5, "two"));
    CHECK(window.add(9.25f, ""));
    CHECK(window.add(12, "four"));
    CHECK(window.count() == 4);
    CHECK(selects(window, -2, -1, -1, 0));  // Before the first line.
    CHECK(selects(window, NAN, -1, -1, 0));
    CHECK(selects(window, -1.5f, -1, 0, 1));
    CHECK(selects(window, 4.99f, -1, 0, 1));
    CHECK(selects(window, 5, 0, 1, 2));
    CHECK(selects(window, 10, 1, 2, 3));  // An instrumental break is a line too.
    CHECK(!strcmp(window.text(2), ""));
    CHECK(selects(window, 12, 2, 3, -1));
    CHECK(selects(window, 500, 2, 3, -1));  // After the last line.
    CHECK(!strcmp(window.text(3), "four"));
    CHECK(!strcmp(window.text(4), ""));
    window.clear();
    CHECK(window.count() == 0);
    CHECK(!strcmp(window.text(3), ""));
  }
  {
    LyricsWindow window;
    CHECK(!window.add(-10.5f, "too early"));
    CHECK(!window.add(604801, "too late"));
    CHECK(!window.add(NAN, "no time"));
    CHECK(!window.add(1, nullptr));
    CHECK(window.add(-10, "a"));
    CHECK(window.add(3, "b"));
    CHECK(!window.add(3, "same time"));
    CHECK(!window.add(2, "backwards"));
    CHECK(window.add(4, "c"));  // A skipped line does not block the good ones after it.
    CHECK(window.add(5, "d"));
    CHECK(window.add(6, "e"));
    CHECK(window.add(604800, "f"));
    CHECK(window.count() == 6);
    CHECK(!window.add(604800, "seventh"));
    CHECK(window.count() == 6);
    CHECK(!strcmp(window.text(2), "c"));
  }
  {
    // 180 two-byte characters fit whole, the rest is cut between characters.
    std::string longLine;
    for (int index = 0; index < 200; index++) longLine += "\xC5\x82";
    LyricsWindow window;
    CHECK(window.add(1, longLine.c_str()));
    CHECK(strlen(window.text(0)) == 360);
    CHECK(longLine.compare(0, 360, window.text(0)) == 0);
    CHECK(window.add(2, std::string(500, 'x').c_str()));
    CHECK(strlen(window.text(1)) == 180);
    // Three-byte characters run out of storage first, still between characters.
    std::string quotes = "x";
    for (int index = 0; index < 200; index++) quotes += "\xE2\x80\x99";
    CHECK(window.add(3, quotes.c_str()));
    CHECK(strlen(window.text(2)) == 358);
    CHECK(window.add(4, "  a\nb\tc"));  // A line break would move the smooth-font cursor.
    CHECK(!strcmp(window.text(3), "a b c"));
  }
  {
    LyricsWindow w;
    CHECK(!w.breakAt(3).active);  // No lyrics.
    w.add(12, "one"); w.add(20, ""); w.add(30, "two"); w.add(40, ""); w.add(44, "three"); w.add(50, "");
    CHECK(!w.breakAt(NAN).active);
    CHECK(w.breakAt(0).active && w.breakAt(0).left == 12 && w.breakAt(0).length == 12);  // Intro.
    CHECK(w.breakAt(10.9f).active && !w.breakAt(11).active);  // The last second belongs to the line.
    CHECK(!w.breakAt(15).active);                             // A line is sung.
    CHECK(w.breakAt(20).active && w.breakAt(20).length == 10 && !w.breakAt(29).active);
    CHECK(!w.breakAt(41).active);                             // 4 s are too short.
    CHECK(w.breakAt(60).active && isnan(w.breakAt(60).left));  // After the last line.

    LyricsWindow s;  // Some lyrics start with an empty line.
    s.add(0, ""); s.add(8, "one");
    CHECK(s.breakAt(2).active && s.breakAt(2).left == 6 && s.breakAt(2).length == 8);
    LyricsWindow e;
    e.add(3, "one");
    CHECK(!e.breakAt(0).active);  // A short intro.
    CHECK(!e.breakAt(9).active);  // The last line stays.
    LyricsWindow b;  // 5 s are a break, 4.9 s are not.
    b.add(1, "one"); b.add(10, ""); b.add(15, "two"); b.add(20, ""); b.add(24.9f, "three");
    CHECK(b.breakAt(10).active && b.breakAt(10).length == 5 && !b.breakAt(20).active);
  }
  CHECK(wrapped("") == "|");
  CHECK(wrapped("short") == "short|");
  CHECK(wrapped("exactly 10") == "exactly 10|");
  CHECK(wrapped("exactly ten") == "exactly|ten");
  CHECK(wrapped("ten chars, then") == "ten chars,|then");  // The space itself may be over the edge.
  CHECK(wrapped("one two three four five") == "one two|three four five");
  CHECK(wrapped("one  two    three") == "one  two|three");
  CHECK(wrapped("extraordinarily long") == "extraordin|arily long");
  CHECK(wrapped("a extraordinarily") == "a|extraordinarily");
  // Never split inside a character: eleven two-byte letters give ten and one.
  CHECK(wrapped("\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82") ==
        "\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82\xC5\x82|\xC5\x82");
  {
    // Not even one character fits: everything is left for the second line.
    size_t rest = 99;
    CHECK(wrapLine("wide", 5, [](size_t bytes) { return (int)bytes * 10; }, rest) == 0);
    CHECK(rest == 0);
  }
  {
    // Measuring stops at the edge, apart from the first check of the whole text.
    int calls = 0;
    size_t rest = 0;
    std::string word(180, 'x');
    CHECK(wrapLine(word.c_str(), 100, [&](size_t bytes) { calls++; return (int)bytes * 10; }, rest) == 10);
    CHECK(rest == 10);
    CHECK(calls == 12);
  }
  {
    // Word times: the character where a word starts and the hundredths after the line.
    LyricsWindow w;
    CHECK(w.add(10, "Paper boats sail", 0, "0:0,6:32,12:61"));
    CHECK(w.timed(0));
    CHECK(w.sung(0, 9.9f) == 0 && w.sung(0, NAN) == 0);
    CHECK(w.sung(0, 10.0f) == 6 && w.sung(0, 10.31f) == 6);
    CHECK(w.sung(0, 10.32f) == 12);
    CHECK(w.sung(0, 10.61f) == 16 && w.sung(0, 500) == 16);
    // Characters become bytes: two Polish letters stand before the second word.
    CHECK(w.add(20, "\xC5\xBC\xC3\xB3\xC5\x82w idzie dalej", 0, "0:0,5:40,11:90"));
    CHECK(w.timed(1) && w.sung(1, 20) == 8 && w.sung(1, 20.4f) == 14 && w.sung(1, 21) == 19);
    // Words may start together.
    CHECK(w.add(30, "one two six", 0, "0:0,4:0,8:50"));
    CHECK(w.timed(2) && w.sung(2, 30) == 8);
    // Without word times the whole line counts, at any position.
    CHECK(w.add(40, "plain line"));
    CHECK(!w.timed(3) && w.sung(3, 0) == 10 && w.sung(3, NAN) == 10);
    CHECK(!w.timed(-1) && !w.timed(4) && w.sung(-1, 50) == 0 && w.sung(4, 50) == 0);
    w.clear();
    CHECK(!w.timed(0) && w.sung(0, 50) == 0);
    CHECK(w.add(10, "Paper boats sail"));
    CHECK(!w.timed(0) && w.sung(0, 0) == 16);
  }
  {
    // Damaged word times leave the line, only without them.
    const char *const damaged[] = {
      "", "x", "0", "0:", ":0", "0:0,", "0:0,6", "0:0,6:x", "0:0;6:32", "0:0 ,6:32", "0:-1", "-1:0",
      "1:0,6:32",            // The first word starts the line.
      "0:0,6:32,6:61",       // Characters go up.
      "0:0,12:32,6:61",
      "0:0,6:61,12:32",      // Times do not go down.
      "0:0,16:32",           // Beyond the text.
      "0:0,99999999999:32", "0:0,6:65536",
    };
    for (const char *words : damaged) {
      LyricsWindow w;
      CHECK(w.add(10, "Paper boats sail", 0, words));
      CHECK(!strcmp(w.text(0), "Paper boats sail"));
      CHECK(!w.timed(0) && w.sung(0, 10) == 16);
    }
    // 32 words are the most.
    std::string text(80, 'a'), words = "0:0";
    for (int i = 1; i < 32; i++) words += "," + std::to_string(i) + ":" + std::to_string(i);
    LyricsWindow w;
    CHECK(w.add(1, text.c_str(), 0, words.c_str()) && w.timed(0) && w.sung(0, 1.305f) == 31);
    CHECK(w.add(2, text.c_str(), 0, (words + ",32:32").c_str()) && !w.timed(1));
    // A word in the part of a line that was cut off.
    CHECK(w.add(3, std::string(200, 'x').c_str(), 0, "0:0,180:5") && !w.timed(2));
    // Leading spaces are dropped from the text, so the characters would no longer fit.
    CHECK(w.add(4, " ab cd ef", 0, "0:0,4:1,7:2") && !w.timed(3));
  }
  {
    // How much of the newest word is sung: from its start to the next one, 0.7 s at most.
    const auto near = [](float a, float b) { return fabsf(a - b) < 0.005f; };
    LyricsWindow w;
    CHECK(w.add(10, "aa bb cc dd", 0, "0:0,3:40,6:240,9:300"));
    CHECK(w.wordPart(0, 9) == 0 && w.wordPart(0, NAN) == 0 && w.wordStart(0, 9) == 0);
    CHECK(w.wordPart(0, 10) < 0.01f && w.wordStart(0, 10) == 0);
    CHECK(near(w.wordPart(0, 10.2f), 0.5f) && w.wordStart(0, 10.2f) == 0);  // 0.4 s long.
    CHECK(w.wordStart(0, 10.4f) == 3 && w.sung(0, 10.4f) == 6 && w.wordPart(0, 10.4f) < 0.01f);
    CHECK(near(w.wordPart(0, 10.75f), 0.5f));  // 2 s to the next word, but 0.7 s at most.
    CHECK(w.wordPart(0, 11.1f) == 1 && w.wordPart(0, 12) == 1 && w.wordStart(0, 12) == 3);
    CHECK(near(w.wordPart(0, 12.7f), 0.5f) && w.wordStart(0, 12.7f) == 6);
    // The last word without a next line takes 0.7 s.
    CHECK(w.wordStart(0, 13.35f) == 9 && near(w.wordPart(0, 13.35f), 0.5f) && w.wordPart(0, 13.7f) == 1 && w.wordPart(0, 99) == 1);
    CHECK(near(w.wordPart(0, 10.2f), 0.5f));  // A seek back takes the part back.
    // With a next line it ends there at the latest.
    CHECK(w.add(13.4f, "ee ff gg", 0, "0:0,3:50,6:50"));
    CHECK(near(w.wordPart(0, 13.2f), 0.5f) && w.wordPart(0, 13.4f) == 1);
    // Words that start together: no time in between, and what has started is sung.
    CHECK(w.wordStart(1, 13.9f) == 6 && w.sung(1, 13.9f) == 8 && w.wordPart(1, 13.9f) < 0.01f);
    CHECK(near(w.wordPart(1, 14.25f), 0.5f));
    CHECK(w.add(20, "hh ii", 0, "0:0,3:0") && w.wordStart(2, 20) == 3 && w.sung(2, 20) == 5 && w.wordPart(2, 20) < 0.01f);
    // A next line before the last word ends it at once.
    CHECK(w.add(20.1f, "jj kk", 0, "0:0,3:900") && w.wordPart(2, 20.1f) == 1);
    CHECK(w.add(40, "plain line"));
    CHECK(w.wordPart(4, 0) == 1 && w.wordPart(4, NAN) == 1 && w.wordPart(-1, 5) == 1 && w.wordPart(5, 5) == 1 && w.wordStart(4, 50) == 0);
  }
  puts("lyrics_window_test: OK");
  return 0;
}
