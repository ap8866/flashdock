#include <zephyr/drivers/gpio.h>
#include <zephyr/kernel.h>
#include <zephyr/sys/printk.h>
#include "bringup.h"

static const struct gpio_dt_spec status_led = GPIO_DT_SPEC_GET(DT_ALIAS(led0), gpios);
static const struct gpio_dt_spec button_led = GPIO_DT_SPEC_GET(DT_ALIAS(led1), gpios);
static const struct gpio_dt_spec user_button = GPIO_DT_SPEC_GET(DT_ALIAS(sw0), gpios);

int main(void)
{
    if (!gpio_is_ready_dt(&status_led) || !gpio_is_ready_dt(&button_led) ||
        !gpio_is_ready_dt(&user_button) ||
        gpio_pin_configure_dt(&status_led, GPIO_OUTPUT_INACTIVE) < 0 ||
        gpio_pin_configure_dt(&button_led, GPIO_OUTPUT_INACTIVE) < 0 ||
        gpio_pin_configure_dt(&user_button, GPIO_INPUT) < 0) {
        printk("FlashDock GPIO init failed\n");
        return 1;
    }

    struct button_filter button = {0};
    uint32_t last_ms = k_uptime_get_32() - 1000U;
    unsigned long sequence = 0;
    printk("FlashDock nRF5340DK cpuapp v" FLASHDOCK_VERSION " READY\n");
    for (;;) {
        uint32_t now = k_uptime_get_32();
        int pressed = gpio_pin_get_dt(&user_button);
        if (pressed < 0) {
            break;
        }
        if (button_pressed(&button, pressed != 0, now)) {
            if (gpio_pin_toggle_dt(&button_led) < 0) {
                break;
            }
            printk("Button pressed\n");
        }
        if ((uint32_t)(now - last_ms) >= 1000U) {
            last_ms += 1000U;
            printk("Heartbeat: %lu\n", sequence++);
        }
        if (gpio_pin_set_dt(&status_led, (uint32_t)(now - last_ms) < 500U) < 0) {
            break;
        }
        k_sleep(K_MSEC(10));
    }
    printk("FlashDock GPIO access failed\n");
    return 1;
}
