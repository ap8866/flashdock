#include <string.h>
#include <zephyr/kernel.h>
#include <zephyr/bluetooth/bluetooth.h>
#include <zephyr/drivers/uart.h>
#include <zephyr/sys/printk.h>

struct report {
    uint32_t ms;
    uint8_t address_type;
    int8_t rssi;
    uint8_t event;
    uint8_t length;
    uint8_t data[31];
};

K_MSGQ_DEFINE(reports, sizeof(struct report), 32, 4);
static struct k_spinlock lock;
static bt_addr_t target;
static bool active;
static atomic_t dropped;
K_MSGQ_DEFINE(commands, sizeof(uint8_t), 128, 1);
static atomic_t overflow;

static void uart_rx(const struct device *dev, void *unused)
{
    ARG_UNUSED(unused);
    if (uart_irq_update(dev) && uart_irq_rx_ready(dev)) {
        uint8_t value;
        while (uart_fifo_read(dev, &value, 1) == 1) {
            if (k_msgq_put(&commands, &value, K_NO_WAIT) != 0) {
                atomic_set(&overflow, 1);
            }
        }
    }
}

static void receive(const bt_addr_le_t *addr, int8_t rssi, uint8_t type,
                    struct net_buf_simple *ad)
{
    if (ad->len > 31 || type > 3 || addr->type > 1) {
        return;
    }
    k_spinlock_key_t key = k_spin_lock(&lock);
    if (active && bt_addr_cmp(&target, &addr->a) == 0) {
        struct report item = {
            .ms = k_uptime_get_32(), .address_type = addr->type,
            .rssi = rssi, .event = type, .length = (uint8_t)ad->len
        };
        memcpy(item.data, ad->data, ad->len);
        if (k_msgq_put(&reports, &item, K_NO_WAIT) != 0) {
            atomic_inc(&dropped);
        }
    }
    k_spin_unlock(&lock, key);
}

static int listen(const char *address)
{
    bt_addr_t parsed;
    if (bt_addr_from_str(address, &parsed) != 0) {
        return -EINVAL;
    }
    const struct bt_le_scan_param params = {
        .type = BT_LE_SCAN_TYPE_PASSIVE,
        .options = BT_LE_SCAN_OPT_NONE,
        .interval = 0x0030,
        .window = 0x0030
    };
    k_msgq_purge(&reports);
    atomic_clear(&dropped);
    int err = bt_le_scan_start(&params, receive);
    if (!err) {
        k_spinlock_key_t key = k_spin_lock(&lock);
        target = parsed;
        active = true;
        k_spin_unlock(&lock, key);
    }
    return err;
}

int main(void)
{
    const struct device *uart = DEVICE_DT_GET(DT_CHOSEN(zephyr_console));
    if (!device_is_ready(uart) || bt_enable(NULL) != 0) {
        printk("FD1 ERROR init\n");
        return 1;
    }
    if (uart_irq_callback_user_data_set(uart, uart_rx, NULL)) {
        return 1;
    }
    uart_irq_rx_enable(uart);
    char line[22];
    size_t used = 0;
    int64_t until = 0;
    int64_t next_status = 0;
    for (;;) {
        int64_t now = k_uptime_get();
        if (until && now >= until) {
            k_spinlock_key_t key = k_spin_lock(&lock);
            active = false;
            k_spin_unlock(&lock, key);
            if (bt_le_scan_stop() != 0) {
                printk("FD1 ERROR stop\n");
                return 1;
            }
            until = 0;
            next_status = 0;
        }
        if (now >= next_status) {
            if (until) {
                printk("FD1 ACTIVE %s %u\n", bt_addr_str(&target), (unsigned)atomic_get(&dropped));
            } else {
                printk("FD1 READY\n");
            }
            next_status = now + 1000;
        }
        uint8_t ch;
        for (int i = 0; i < 64 && k_msgq_get(&commands, &ch, K_NO_WAIT) == 0; i++) {
            if (atomic_set(&overflow, 0)) {
                k_msgq_purge(&commands);
                used = sizeof(line);
                break;
            }
            if (ch == '\n') {
                if (!until && used == 21 && memcmp(line, "FD1 ", 4) == 0) {
                    line[used] = 0;
                    if (listen(line + 4) == 0) {
                        until = k_uptime_get() + 60000;
                        next_status = 0;
                    } else {
                        printk("FD1 ERROR start\n");
                    }
                }
                used = 0;
            } else if (used < sizeof(line)) {
                line[used++] = (char)ch;
            }
        }
        struct report item;
        if (until && k_msgq_get(&reports, &item, K_NO_WAIT) == 0) {
            char hex[63];
            static const char digits[] = "0123456789ABCDEF";
            for (size_t j = 0; j < item.length; j++) {
                hex[2*j] = digits[item.data[j] >> 4];
                hex[2*j+1] = digits[item.data[j] & 15];
            }
            hex[2*item.length] = 0;
            printk("FD1 ADV %u %s %u %d %u %s\n", item.ms, bt_addr_str(&target),
                   item.address_type, item.rssi, item.event, item.length ? hex : "-");
        } else {
            k_sleep(K_MSEC(1));
        }
    }
}
