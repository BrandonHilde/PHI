/* The example library in C: a few functions taking and giving each kind of value (numbers,
   text, a buffer, a struct), small enough to check by eye. example.phi names it for
   Windows, macOS and 64-bit Linux, and example_phi.phi is the same library in PHI, for the
   systems that call no C. build.sh makes it. */
#include <stdint.h>
#include <string.h>

#if defined(_WIN32)
#define API __declspec(dllexport)
#else
#define API __attribute__((visibility("default")))
#endif

typedef struct { int x; int y; } Point;

API int MadeIn(void) { return 1; }                  /* 1: C (the PHI library's says 2) */
API int Add(int a, int b) { return a + b; }
API int64_t Wide(int64_t a, int64_t b) { return a * b; }
API double Half(double x) { return x / 2; }
API int Length(const char *text) { return (int)strlen(text); }
API void Fill(unsigned char *to, int count, int value) { memset(to, value, (size_t)count); }
API Point Middle(Point a, Point b) { Point m = { (a.x + b.x) / 2, (a.y + b.y) / 2 }; return m; }
API int Area(Point corner) { return corner.x * corner.y; }
API int Triple(int a) { return a * 3; }            /* only in C: the PHI library hasn't got it */
