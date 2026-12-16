#include <assert.h>
#include "../firmware/common/bringup.h"

int main(void)
{
    struct button_filter button = {0};
    assert(!button_pressed(&button, false, 0));
    assert(!button_pressed(&button, true, 10));
    assert(!button_pressed(&button, false, 20)); /* bounce */
    assert(!button_pressed(&button, true, 22));
    assert(!button_pressed(&button, true, 51));
    assert(button_pressed(&button, true, 52));
    assert(!button_pressed(&button, true, 2000)); /* held */
    assert(!button_pressed(&button, false, 2010));
    assert(!button_pressed(&button, true, 2020)); /* incomplete release */
    assert(!button_pressed(&button, true, 2060));
    assert(!button_pressed(&button, false, 2070));
    assert(!button_pressed(&button, false, 2100));
    assert(!button_pressed(&button, true, UINT32_MAX - 10));
    assert(!button_pressed(&button, true, 18));
    assert(button_pressed(&button, true, 19)); /* rollover */
    return 0;
}
