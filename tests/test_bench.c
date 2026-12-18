#include <assert.h>
#include "../firmware/common/bench.h"

static uint8_t applied;
static uint8_t configure(uint8_t value) { applied = value; return value; }

int main(void)
{
    struct bench_parser p = {0};
    uint8_t out[BENCH_SIZE];
    uint8_t cmd[BENCH_SIZE] = {0xA5, 2, 0x11};
    for (uint8_t n = 0; n <= BENCH_PAYLOAD; ++n) {
        cmd[3] = n;
        cmd[n + 4] = bench_xor(cmd, n + 4);
        for (uint8_t i = 0; i < n + 4; ++i) {
            assert(!bench_push(&p, cmd[i], 10, 1, configure, out));
        }
        assert(bench_push(&p, cmd[n + 4], 10, 1, configure, out) == n + 5);
        assert(out[1] == 0x82 && !bench_xor(out, n + 5));
        assert(!memcmp(cmd + 2, out + 2, n + 2));
    }
    uint8_t config[] = {0xA5, 5, 3, 1, 2, 0};
    for (uint8_t i = 0; i < 6; ++i) assert(!bench_push(&p, config[i], 20, 1, configure, out));
    assert(!applied);
    config[5] = bench_xor(config, 5);
    for (uint8_t i = 0; i < 6; ++i) assert(!bench_push(&p, config[i], 30, 2, NULL, out));
    for (uint8_t i = 0; i < 6; ++i) assert(!bench_push(&p, config[i], i ? 300 : 40, 1, configure, out));
    assert(!applied);
    for (uint8_t i = 0; i < 6; ++i) bench_push(&p, config[i], 400, 1, configure, out);
    assert(applied == 2 && out[1] == 0x85);
    return 0;
}
