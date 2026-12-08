// relay.phi in C, line for line where C allows: the same work, the same checksums.
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#define MESSAGES 100000
#define SIZE 12
#define MOVE 3
#define ROUNDS 500
#define CHECKS 50
#define SLOTS 4096u
#define CLIENTS 1500
#define LOOKUPS 10000000
#define ENTITIES 2000
#define WORLD 4096
#define CELL 64
#define CELLS 64
#define RADIUS 48
#define TICKS 1000
#define LINES 500000

typedef struct { int32_t x, y, vx, vy; uint32_t id; int32_t near; } Entity;

static uint8_t buffer[MESSAGES * SIZE];
static uint32_t crc_table[256];
static uint32_t keys[SLOTS];
static uint32_t values[SLOTS];
static uint32_t clients[CLIENTS];
static Entity world[ENTITIES];
static int32_t heads[CELLS * CELLS];
static int32_t next[ENTITIES];
static uint32_t seed = 2463534242u;

static int32_t Random(uint32_t limit)
{
    seed ^= seed << 13;
    seed ^= seed >> 17;
    seed ^= seed << 5;
    return (int32_t)(seed % limit);
}

// ---------------------------------------------------------------- 1: pack

static void Put16(int32_t pos, uint32_t value)
{
    buffer[pos] = (uint8_t)(value >> 8);
    buffer[pos + 1] = (uint8_t)value;
}

static void Put32(int32_t pos, uint32_t value)
{
    buffer[pos] = (uint8_t)(value >> 24);
    buffer[pos + 1] = (uint8_t)(value >> 16);
    buffer[pos + 2] = (uint8_t)(value >> 8);
    buffer[pos + 3] = (uint8_t)value;
}

static void Fill(int32_t r)
{
    for (int32_t i = 0; i < MESSAGES; i++)
    {
        int32_t pos = i * SIZE;
        buffer[pos] = MOVE;
        buffer[pos + 1] = (uint8_t)((i + r) & 0xFF);
        Put32(pos + 2, (uint32_t)(1000 + i));
        Put16(pos + 6, (uint32_t)(i * 3 + r));
        Put16(pos + 8, (uint32_t)(i * 7));
        Put16(pos + 10, (uint32_t)i);
    }
}

static uint32_t Pack(void)
{
    uint32_t sum = 0;
    for (int32_t r = 0; r < ROUNDS; r++)
    {
        Fill(r);
        sum = sum * 31 + buffer[(r * 4999 + 7) % (MESSAGES * SIZE)];
    }
    return sum;
}

// ---------------------------------------------------------------- 2: unpack

static uint32_t Get16(int32_t pos) { return (uint32_t)buffer[pos] << 8 | buffer[pos + 1]; }

static uint32_t Get32(int32_t pos)
{
    return (uint32_t)buffer[pos] << 24 | (uint32_t)buffer[pos + 1] << 16 | (uint32_t)buffer[pos + 2] << 8 | buffer[pos + 3];
}

static void MakeCrcTable(void)
{
    for (uint32_t n = 0; n < 256; n++)
    {
        uint32_t c = n;
        for (int32_t k = 0; k < 8; k++)
            c = (c & 1) == 1 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        crc_table[n] = c;
    }
}

static uint32_t Crc(int32_t pos, int32_t count)
{
    uint32_t c = 0xFFFFFFFFu;
    for (int32_t k = pos; k < pos + count; k++)
        c = crc_table[(c ^ buffer[k]) & 0xFF] ^ (c >> 8);
    return c ^ 0xFFFFFFFFu;
}

static uint32_t Unpack(void)
{
    Fill(0);
    MakeCrcTable();
    uint32_t total = 0;
    for (int32_t r = 0; r < CHECKS; r++)
        for (int32_t i = 0; i < MESSAGES; i++)
        {
            int32_t pos = i * SIZE;
            if (buffer[pos] == MOVE)
            {
                uint32_t crc = Crc(pos, SIZE);
                total = total + Get32(pos + 2) + Get16(pos + 6) + Get16(pos + 8) + (crc >> 16) + (uint32_t)r;
            }
        }
    return total;
}

// ---------------------------------------------------------------- 3: sessions

static uint32_t Slot(uint32_t key) { return (key * 2654435761u) >> 20; }

static void Insert(uint32_t key, uint32_t value)
{
    uint32_t slot = Slot(key);
    while (keys[slot] != 0 && keys[slot] != key)
        slot = (slot + 1) & (SLOTS - 1);
    keys[slot] = key;
    values[slot] = value;
}

static uint32_t Find(uint32_t key)
{
    uint32_t slot = Slot(key);
    while (keys[slot] != 0)
    {
        if (keys[slot] == key) return values[slot];
        slot = (slot + 1) & (SLOTS - 1);
    }
    return 0xFFFFFFFFu;
}

static uint32_t Sessions(void)
{
    seed = 2463534242u;
    for (int32_t c = 0; c < CLIENTS; c++)
    {
        uint32_t key = (uint32_t)Random(65536) << 16 | (uint32_t)Random(65536) | 1;
        clients[c] = key;
        Insert(key, (uint32_t)c);
    }
    uint32_t found = 0, strangers = 0;
    for (int32_t i = 0; i < LOOKUPS; i++)
    {
        int32_t pick = Random(CLIENTS);
        if ((int64_t)Find(clients[pick]) == pick) found++;
        if (Find(clients[pick] ^ 0x5BD10000u) == 0xFFFFFFFFu) strangers++;
    }
    return found * 7 + strangers;
}

// ---------------------------------------------------------------- 4: world

static void Move(void)
{
    for (int32_t i = 0; i < ENTITIES; i++)
    {
        world[i].x += world[i].vx;
        world[i].y += world[i].vy;
        if (world[i].x < 0)
        {
            world[i].x = -world[i].x;
            world[i].vx = -world[i].vx;
        }
        else if (world[i].x >= WORLD)
        {
            world[i].x = 2 * WORLD - 1 - world[i].x;
            world[i].vx = -world[i].vx;
        }
        if (world[i].y < 0)
        {
            world[i].y = -world[i].y;
            world[i].vy = -world[i].vy;
        }
        else if (world[i].y >= WORLD)
        {
            world[i].y = 2 * WORLD - 1 - world[i].y;
            world[i].vy = -world[i].vy;
        }
    }
}

static void Grid(void)
{
    for (int32_t c = 0; c < CELLS * CELLS; c++) heads[c] = -1;
    for (int32_t i = 0; i < ENTITIES; i++)
    {
        int32_t c = world[i].x / CELL + world[i].y / CELL * CELLS;
        next[i] = heads[c];
        heads[c] = i;
    }
}

static int32_t Near(int32_t i)
{
    int32_t count = 0;
    int32_t cx = world[i].x / CELL;
    int32_t cy = world[i].y / CELL;
    for (int32_t y = cy - 1; y <= cy + 1; y++)
        for (int32_t x = cx - 1; x <= cx + 1; x++)
            if (x >= 0 && x < CELLS && y >= 0 && y < CELLS)
            {
                int32_t j = heads[y * CELLS + x];
                while (j >= 0)
                {
                    if (j != i)
                    {
                        int32_t dx = world[j].x - world[i].x;
                        int32_t dy = world[j].y - world[i].y;
                        if (dx * dx + dy * dy <= RADIUS * RADIUS) count++;
                    }
                    j = next[j];
                }
            }
    return count;
}

static uint32_t World(void)
{
    seed = 2463534242u;
    for (int32_t i = 0; i < ENTITIES; i++)
    {
        world[i].x = Random(WORLD);
        world[i].y = Random(WORLD);
        world[i].vx = Random(33) - 16;
        world[i].vy = Random(33) - 16;
        world[i].id = (uint32_t)i;
    }
    uint32_t sum = 0;
    for (int32_t t = 0; t < TICKS; t++)
    {
        Move();
        Grid();
        for (int32_t i = 0; i < ENTITIES; i++)
        {
            world[i].near = Near(i);
            sum = sum * 31 + (uint32_t)world[i].near;
        }
    }
    return sum;
}

// ---------------------------------------------------------------- 5: text

static char *AddText(char *to, const char *text)
{
    while (*text) *to++ = *text++;
    return to;
}

static char *AddNumber(char *to, int32_t n)
{
    char digits[12];
    int count = 0;
    uint32_t u = n < 0 ? 0u - (uint32_t)n : (uint32_t)n;
    do { digits[count++] = (char)('0' + u % 10); u /= 10; } while (u != 0);
    if (n < 0) *to++ = '-';
    while (count > 0) *to++ = digits[--count];
    return to;
}

static uint32_t Text(void)
{
    uint32_t hash = 2166136261u;
    int32_t length = 0;
    char line[64];
    for (int32_t t = 0; t < LINES; t++)
    {
        char *end = line;
        end = AddText(end, "tick ");
        end = AddNumber(end, t);
        end = AddText(end, ": ");
        end = AddNumber(end, t * 7 % 1000);
        end = AddText(end, " players, best ");
        end = AddNumber(end, t * 13);
        end = AddText(end, " at ");
        end = AddNumber(end, t % 60);
        end = AddText(end, "s");
        int32_t len = (int32_t)(end - line);
        length += len;
        for (int32_t k = 0; k < len; k++)
            hash = (hash ^ (uint8_t)line[k]) * 16777619u;
    }
    return hash + (uint32_t)length;
}

int main(int argc, char **argv)
{
    int part = 0;
    if (argc > 1 && argv[1][0] >= '1' && argv[1][0] <= '5') part = argv[1][0] - '0';
    if (part == 0 || part == 1) printf("pack: %u\n", Pack());
    if (part == 0 || part == 2) printf("unpack: %u\n", Unpack());
    if (part == 0 || part == 3) printf("sessions: %u\n", Sessions());
    if (part == 0 || part == 4) printf("world: %u\n", World());
    if (part == 0 || part == 5) printf("text: %u\n", Text());
    return 0;
}
