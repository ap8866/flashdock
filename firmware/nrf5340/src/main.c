#include <zephyr/drivers/gpio.h>
#include <zephyr/kernel.h>
#include <zephyr/sys/printk.h>
#include "bringup.h"
#include "bench.h"
#include <zephyr/drivers/uart.h>

static const struct device *const console = DEVICE_DT_GET(DT_CHOSEN(zephyr_console));
K_MSGQ_DEFINE(rx_queue, sizeof(uint8_t), 128, 1);
static atomic_t overflow;

static void receive(const struct device *dev, void *unused)
{
    ARG_UNUSED(unused);
    if (uart_irq_update(dev) && uart_irq_rx_ready(dev)) {
        uint8_t value;
        while (uart_fifo_read(dev, &value, 1) == 1) {
            if (k_msgq_put(&rx_queue, &value, K_NO_WAIT) != 0) {
                atomic_set(&overflow, 1);
            }
        }
    }
}

static const struct gpio_dt_spec status_led = GPIO_DT_SPEC_GET(DT_ALIAS(led0), gpios);
static const struct gpio_dt_spec button_led = GPIO_DT_SPEC_GET(DT_ALIAS(led1), gpios);
static const struct gpio_dt_spec user_button = GPIO_DT_SPEC_GET(DT_ALIAS(sw0), gpios);

static const struct gpio_dt_spec indicator = GPIO_DT_SPEC_GET(DT_ALIAS(led2), gpios);
static const struct gpio_dt_spec input_a = GPIO_DT_SPEC_GET(DT_PATH(zephyr_user), input_a_gpios);
static const struct gpio_dt_spec input_b = GPIO_DT_SPEC_GET(DT_PATH(zephyr_user), input_b_gpios);

static uint8_t sample_gpio(bool pulse)
{
    if (pulse && gpio_pin_set_dt(&indicator, 1) < 0) return 0xFFU;
    const struct gpio_dt_spec *pins[] = {&input_a, &input_b, &user_button, &status_led, &indicator};
    uint8_t state = 0;
    for (uint8_t i = 0; i < ARRAY_SIZE(pins); ++i) {
        int value = gpio_pin_get_dt(pins[i]);
        if (value < 0) return 0xFFU;
        if (value) state |= (uint8_t)(1U << i);
    }
    return state;
}

int main(void)
{
    if (!gpio_is_ready_dt(&status_led) || !gpio_is_ready_dt(&button_led) ||
        !gpio_is_ready_dt(&user_button) ||
        !gpio_is_ready_dt(&input_a) || !gpio_is_ready_dt(&input_b) ||
        !gpio_is_ready_dt(&indicator) ||
        gpio_pin_configure_dt(&input_a, GPIO_INPUT) < 0 ||
        gpio_pin_configure_dt(&input_b, GPIO_INPUT) < 0 ||
        gpio_pin_configure_dt(&indicator, GPIO_OUTPUT_INACTIVE | GPIO_INPUT) < 0 ||
        gpio_pin_configure_dt(&status_led, GPIO_OUTPUT_INACTIVE | GPIO_INPUT) < 0 ||
        gpio_pin_configure_dt(&button_led, GPIO_OUTPUT_INACTIVE) < 0 ||
        gpio_pin_configure_dt(&user_button, GPIO_INPUT) < 0) {
        printk("FlashDock GPIO init failed\n");
        return 1;
    }

    if (!device_is_ready(console) || uart_irq_callback_user_data_set(console, receive, NULL)) {
        return 1;
    }
    uart_irq_rx_enable(console);
    struct bench_parser parser = {.gpio = sample_gpio};
    uint8_t reply[BENCH_SIZE];
    struct button_filter button = {0};
    uint32_t last_ms = k_uptime_get_32() - 1000U;
    unsigned long sequence = 0;
    printk("FlashDock nRF5340DK cpuapp v" FLASHDOCK_VERSION " READY\n");
    for (;;) {
        uint32_t now = k_uptime_get_32();
        if (bench_pulse_expired(&parser, now) && gpio_pin_set_dt(&indicator, 0) < 0) break;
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
        if (atomic_clear(&overflow)) {
            k_msgq_purge(&rx_queue);
            bench_rx_reset(&parser);
        }
        uint8_t value;
        for (uint8_t i = 0; i < 64U && !atomic_get(&overflow) &&
             k_msgq_get(&rx_queue, &value, K_NO_WAIT) == 0; ++i) {
            uint8_t size = bench_push(&parser, value, now, 2U, NULL, reply);
            for (uint8_t j = 0; j < size; ++j) {
                uart_poll_out(console, reply[j]);
            }
        }
        k_sleep(K_MSEC(1));
    }
    printk("FlashDock GPIO access failed\n");
    return 1;
}
