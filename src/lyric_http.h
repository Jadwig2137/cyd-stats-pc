#pragma once

#include <stdlib.h>
#include <string.h>

#include "lyric_pictures.h"

// Collects the body of a picture sent over Wi-Fi. The memory is taken only while one arrives.
class LyricUpload {
 public:
  // Called for every part. start and write are the names the web server has for the first call and for data.
  template <typename Raw, typename Status>
  void take(const Raw &raw, bool authorized, Status start, Status write) {
    if (raw.status == start) {
      clear();
      if (authorized) data_ = (uint8_t *)malloc(LyricPictures::kMaxMessage);
    } else if (raw.status == write && data_) {
      if (raw.currentSize > LyricPictures::kMaxMessage - length_) clear();
      else {
        memcpy(data_ + length_, raw.buf, raw.currentSize);
        length_ += raw.currentSize;
      }
    }
  }

  // Null when the request had no usable body.
  const uint8_t *data() const { return data_; }
  size_t length() const { return length_; }
  void clear() {
    free(data_);
    data_ = nullptr;
    length_ = 0;
  }

 private:
  uint8_t *data_ = nullptr;
  size_t length_ = 0;
};
