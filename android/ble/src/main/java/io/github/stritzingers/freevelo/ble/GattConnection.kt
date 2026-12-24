package io.github.stritzingers.freevelo.ble

import android.annotation.SuppressLint
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCallback
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothGattDescriptor
import android.bluetooth.BluetoothProfile
import android.bluetooth.BluetoothStatusCodes
import android.content.Context
import android.os.Build
import android.os.Handler
import android.os.SystemClock
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID

/**
 * One GATT connection. Android allows only one outstanding GATT operation per connection,
 * so all reads, writes and subscriptions go through a queue.
 * State is only touched on the main thread (callbacks are posted to [handler]).
 */
@SuppressLint("MissingPermission")
internal class GattConnection(
    private val context: Context,
    private val device: BluetoothDevice,
    private val listener: BleListener,
    private val byteLog: ByteLog?,
    private val handler: Handler,
    /** Bluetooth headphones are connected to the phone (they need radio time too). */
    private val headphonesConnected: () -> Boolean = { false },
) {
    private sealed class Op {
        data class Subscribe(val characteristic: BluetoothGattCharacteristic, val indicate: Boolean) : Op()
        class Write(val characteristic: BluetoothGattCharacteristic, val data: ByteArray) : Op()
        data class Read(val characteristic: BluetoothGattCharacteristic) : Op()
        object Ready : Op()
    }

    val address: String = device.address

    /** Android may return no name after a reconnect, so remember the last known one. */
    private var name: String? = device.name

    private var gatt: BluetoothGatt? = null
    private val queue = ArrayDeque<Op>()
    private var current: Op? = null
    private var closed = false
    private var reconnectAttempts = 0
    private var services: Set<UUID> = emptySet()

    /** A trainer (FTMS or Tacx FE-C): keeps the short connection interval after the set-up (see [wantedPriority]). */
    private var isTrainer = false

    /** Discovery and subscriptions of the current link are done. */
    private var setUpDone = false

    /** The connection priority Android accepted on the current link; null: none asked for yet. */
    private var priority: Int? = null

    /** When the link came up and when its services were known ([SystemClock.elapsedRealtime]), for the set-up times. */
    private var connectedAtMs = 0L
    private var discoveredAtMs = 0L

    /** Failed attempts to start [current] (the stack was still busy). */
    private var startFailures = 0

    /** Operations that timed out one after the other: the link or the stack is stuck. */
    private var timeoutsInARow = 0

    /** Finds links that are up but useless: no services, or a strap that sends nothing. */
    private val check = LinkCheck()

    /** Looks every few seconds whether a connected strap still sends; does nothing for other devices. */
    private val watch = object : Runnable {
        override fun run() {
            if (check.isSilent(SystemClock.uptimeMillis())) {
                forceReconnect("Connected, but no heart rate")
            } else {
                handler.postDelayed(this, WATCH_INTERVAL_MS)
            }
        }
    }

    private val opTimeout = Runnable {
        val op = current ?: return@Runnable
        listener.onError(address, "GATT operation timed out: ${op.javaClass.simpleName} on ${describe(op)}")
        if (op is Op.Write) listener.onWriteResult(address, op.characteristic.uuid, false)
        timeoutsInARow++
        if (timeoutsInARow >= MAX_TIMEOUTS_IN_A_ROW) {
            forceReconnect("Bluetooth link not responding")
            return@Runnable
        }
        current = null
        next()
    }

    /** Tries to start [current] again (Android refuses a new operation while the previous one is still running). */
    private val retryStart = Runnable {
        val g = gatt
        val op = current
        if (g != null && op != null) start(g, op)
    }

    private val reconnect = Runnable { if (!closed) connect() }

    private val discover = Runnable {
        val g = gatt
        if (g != null && !g.discoverServices()) {
            listener.onError(address, "Service discovery could not be started")
            g.disconnect()
        }
    }

    fun connect() {
        closed = false
        handler.removeCallbacks(reconnect)
        gatt?.close() // never two connections to the same device
        gatt = null
        listener.onConnectionStateChanged(address, ConnectionState.CONNECTING)
        // First try a direct connection (fast). If that did not work, let Android wait for the device instead:
        // a direct attempt gives up after 30 s (status 147) and keeps the radio busy all that time, which a device
        // that is asleep or out of range (a heart rate strap without skin contact) turned into an endless loop
        // that also took radio time from the trainer.
        val autoConnect = reconnectAttempts >= DIRECT_ATTEMPTS
        val g = device.connectGatt(context, autoConnect, callback, BluetoothDevice.TRANSPORT_LE)
        gatt = g
        if (g == null) {
            // E.g. Bluetooth just switched off: no callback will ever come, so try again later ourselves.
            listener.onError(address, "Could not connect, trying again")
            scheduleReconnect()
        }
    }

    /** Bluetooth was switched on again: connect right away instead of waiting for the next attempt. */
    fun onBluetoothOn() {
        if (closed || gatt != null) return
        reconnectAttempts = 0
        connect()
    }

    /** Bluetooth is switching off: every link is gone, whether or not Android still reports it. */
    fun onBluetoothOff() {
        val g = gatt ?: return
        handleDisconnect(g, BluetoothGatt.GATT_SUCCESS)
    }

    fun close() {
        closed = true
        handler.removeCallbacks(opTimeout)
        handler.removeCallbacks(retryStart)
        handler.removeCallbacks(reconnect)
        handler.removeCallbacks(discover)
        handler.removeCallbacks(watch)
        queue.clear()
        current = null
        gatt?.let {
            it.disconnect()
            it.close()
        }
        gatt = null
        listener.onConnectionStateChanged(address, ConnectionState.DISCONNECTED)
    }

    fun write(uuid: UUID, data: ByteArray): Boolean {
        val characteristic = find(uuid) ?: return false
        enqueue(Op.Write(characteristic, data.copyOf()))
        return true
    }

    fun read(uuid: UUID): Boolean {
        val characteristic = find(uuid) ?: return false
        enqueue(Op.Read(characteristic))
        return true
    }

    private fun find(uuid: UUID): BluetoothGattCharacteristic? =
        gatt?.services?.firstNotNullOfOrNull { it.getCharacteristic(uuid) }

    private fun enqueue(op: Op) {
        queue.addLast(op)
        if (current == null) next()
    }

    private fun next() {
        handler.removeCallbacks(opTimeout)
        handler.removeCallbacks(retryStart)
        val g = gatt
        val op = queue.removeFirstOrNull()
        if (g == null || op == null) {
            current = null
            return
        }
        current = op
        startFailures = 0
        start(g, op)
    }

    private fun start(g: BluetoothGatt, op: Op) {
        val started = when (op) {
            is Op.Subscribe -> subscribe(g, op)
            is Op.Write -> {
                if (startFailures == 0) byteLog?.append(address, op.characteristic.uuid, ByteLog.Direction.WRITE, op.data)
                writeCharacteristic(g, op.characteristic, op.data)
            }
            is Op.Read -> g.readCharacteristic(op.characteristic)
            Op.Ready -> {
                onSetUpDone(g)
                listener.onConnectionStateChanged(address, ConnectionState.READY)
                listener.onReady(address, services)
                current = null
                handler.post { if (current == null) next() }
                return
            }
        }

        if (started) {
            handler.postDelayed(opTimeout, OP_TIMEOUT_MS)
            return
        }

        // Usually the stack is still busy with an earlier operation (e.g. one that timed out here but is still
        // running in Android): wait a little and try the same operation again instead of dropping the whole queue.
        startFailures++
        if (startFailures < MAX_START_ATTEMPTS) {
            handler.postDelayed(retryStart, START_RETRY_DELAY_MS)
            return
        }

        listener.onError(address, "Could not start ${op.javaClass.simpleName} on ${describe(op)}")
        if (op is Op.Write) listener.onWriteResult(address, op.characteristic.uuid, false)
        if (timeoutsInARow > 0) {
            // A timeout and then a stack that stays busy: only a new connection helps.
            forceReconnect("Bluetooth link stuck")
            return
        }
        current = null
        handler.post { if (current == null) next() }
    }

    private fun opDone() {
        handler.removeCallbacks(opTimeout)
        handler.removeCallbacks(retryStart)
        timeoutsInARow = 0
        current = null
        next()
    }

    /** True if a completion callback belongs to the running operation (not to one that already timed out). */
    private fun isCurrent(characteristic: UUID, write: Boolean): Boolean = when (val op = current) {
        is Op.Write -> write && op.characteristic.uuid == characteristic
        is Op.Read -> !write && op.characteristic.uuid == characteristic
        else -> false
    }

    /** Drops the link and connects again (it reports RECONNECTING like a lost connection). */
    private fun forceReconnect(reason: String) {
        val g = gatt ?: return
        listener.onError(address, "$reason, reconnecting")
        g.disconnect()
        handleDisconnect(g, BluetoothGatt.GATT_SUCCESS)
    }

    /**
     * The search for the services ended without an error, but the list is empty or incomplete ([problem]): connect
     * again. Android keeps its own copy of the list and could answer with it the next time too, so that is dropped
     * first (a hidden method; without it on some phone, the new connection has to do).
     */
    private fun setUpFailed(g: BluetoothGatt, problem: String) {
        logLink("$problem after ${seconds(SystemClock.elapsedRealtime() - connectedAtMs)} s (${g.services.size} services)")
        try {
            g.javaClass.getMethod("refresh").invoke(g)
        } catch (e: ReflectiveOperationException) {
            logLink("services not refreshed: $e")
        }
        forceReconnect(problem)
    }

    private fun describe(op: Op): String = when (op) {
        is Op.Subscribe -> GattUuids.shortName(op.characteristic.uuid)
        is Op.Write -> GattUuids.shortName(op.characteristic.uuid)
        is Op.Read -> GattUuids.shortName(op.characteristic.uuid)
        Op.Ready -> "-"
    }

    private fun subscribe(g: BluetoothGatt, op: Op.Subscribe): Boolean {
        if (!g.setCharacteristicNotification(op.characteristic, true)) return false
        val descriptor = op.characteristic.getDescriptor(GattUuids.CLIENT_CHARACTERISTIC_CONFIG) ?: return false
        val value = if (op.indicate) {
            BluetoothGattDescriptor.ENABLE_INDICATION_VALUE
        } else {
            BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE
        }
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            g.writeDescriptor(descriptor, value) == BluetoothStatusCodes.SUCCESS
        } else {
            @Suppress("DEPRECATION")
            descriptor.value = value
            @Suppress("DEPRECATION")
            g.writeDescriptor(descriptor)
        }
    }

    private fun writeCharacteristic(g: BluetoothGatt, characteristic: BluetoothGattCharacteristic, data: ByteArray): Boolean {
        val writeType = if ((characteristic.properties and BluetoothGattCharacteristic.PROPERTY_WRITE) != 0) {
            BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT
        } else {
            BluetoothGattCharacteristic.WRITE_TYPE_NO_RESPONSE
        }
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            g.writeCharacteristic(characteristic, data, writeType) == BluetoothStatusCodes.SUCCESS
        } else {
            @Suppress("DEPRECATION")
            characteristic.writeType = writeType
            @Suppress("DEPRECATION")
            characteristic.value = data
            @Suppress("DEPRECATION")
            g.writeCharacteristic(characteristic)
        }
    }

    /** Queues subscriptions and initial reads after service discovery. */
    private fun setUp(g: BluetoothGatt) {
        val characteristics = g.services.flatMap { it.characteristics }
        services = g.services.map { it.uuid }.toSet()
        discoveredAtMs = SystemClock.elapsedRealtime()
        byteLog?.comment(describeGatt(g))
        isTrainer = GattUuids.FITNESS_MACHINE_SERVICE in services || GattUuids.TACX_FEC_SERVICE in services
        // Refused when the link came up (a parameter update still running, say): asked once more.
        applyPriority(g)

        for (uuid in GattUuids.SUBSCRIBE) {
            val ch = characteristics.firstOrNull { it.uuid == uuid } ?: continue
            val canNotify = (ch.properties and BluetoothGattCharacteristic.PROPERTY_NOTIFY) != 0
            val canIndicate = (ch.properties and BluetoothGattCharacteristic.PROPERTY_INDICATE) != 0
            if (canNotify || canIndicate) {
                queue.addLast(Op.Subscribe(ch, indicate = canIndicate && !canNotify))
            }
        }
        for (uuid in GattUuids.READ_ON_CONNECT) {
            val ch = characteristics.firstOrNull { it.uuid == uuid } ?: continue
            if ((ch.properties and BluetoothGattCharacteristic.PROPERTY_READ) != 0) {
                queue.addLast(Op.Read(ch))
            }
        }
        queue.addLast(Op.Ready)
        if (current == null) next()
    }

    /** Human readable list of services and characteristics, written to the byte log for diagnostics. */
    private fun describeGatt(g: BluetoothGatt): String = buildString {
        device.name?.let { name = it }
        append("GATT ").append(address).append(" (").append(name ?: "?").append(")")
        for (service in g.services) {
            append("\n  service ").append(GattUuids.shortName(service.uuid))
            for (ch in service.characteristics) {
                val p = ch.properties
                val props = listOfNotNull(
                    "R".takeIf { (p and BluetoothGattCharacteristic.PROPERTY_READ) != 0 },
                    "W".takeIf { (p and BluetoothGattCharacteristic.PROPERTY_WRITE) != 0 },
                    "WnR".takeIf { (p and BluetoothGattCharacteristic.PROPERTY_WRITE_NO_RESPONSE) != 0 },
                    "N".takeIf { (p and BluetoothGattCharacteristic.PROPERTY_NOTIFY) != 0 },
                    "I".takeIf { (p and BluetoothGattCharacteristic.PROPERTY_INDICATE) != 0 },
                ).joinToString("/")
                append("\n    char ").append(GattUuids.shortName(ch.uuid)).append(" [").append(props).append("]")
            }
        }
    }

    /**
     * Every link starts on the short connection interval (7.5–15 ms instead of Android's default 30–50 ms): service
     * discovery and the subscriptions are a hundred or more request/answer pairs, each waiting for the next
     * connection event. A Tacx Neo with its many services took 17 s from CONNECTED to READY on the default interval
     * (a heart rate strap 2 s); the "set up in" line in the app's log shows the times now. Asked for before discovery,
     * after every reconnect (Android forgets it).
     *
     * After the set-up a trainer keeps it: it sends 10+ notifications a second (FE-C, Cycling Power and Zwift data on
     * a Neo) and takes every command; with more chances per second a link with interference catches up instead of
     * falling seconds behind (seen on a Neo: 2–12 s between notifications for a minute and a half). Heart rate straps
     * and controllers go back to the default: they send once a second.
     *
     * Except while Bluetooth headphones are connected: audio takes radio time at fixed slots, and a trainer holding a
     * connection event every 7.5–15 ms on top of that left the heart rate strap too little (lost connection, not back
     * for over a minute, fine with the headphones off). Then the trainer goes to the default interval too, which
     * still carries its data easily (several packets per connection event), and back when the headphones are gone.
     */
    private fun wantedPriority(): Int = when {
        !setUpDone -> BluetoothGatt.CONNECTION_PRIORITY_HIGH
        isTrainer && !headphonesConnected() -> BluetoothGatt.CONNECTION_PRIORITY_HIGH
        else -> BluetoothGatt.CONNECTION_PRIORITY_BALANCED
    }

    /** Asks Android for [wantedPriority] if the link is not on it yet. */
    private fun applyPriority(g: BluetoothGatt) {
        val wanted = wantedPriority()
        if (wanted == priority) return
        val ok = g.requestConnectionPriority(wanted)
        val name = if (wanted == BluetoothGatt.CONNECTION_PRIORITY_HIGH) "high" else "balanced"
        logLink(if (ok) "$name connection priority requested" else "$name connection priority refused")
        if (ok) priority = wanted
    }

    /** Bluetooth headphones connected or disconnected: the trainer's link gives up or takes back its radio time. */
    fun onHeadphonesChanged() {
        val g = gatt ?: return
        if (setUpDone) applyPriority(g)
    }

    /** The set-up is done: the priority for riding, and the set-up times in the app's log. */
    private fun onSetUpDone(g: BluetoothGatt) {
        setUpDone = true
        applyPriority(g)
        val now = SystemClock.elapsedRealtime()
        val discovery = seconds(discoveredAtMs - connectedAtMs)
        val total = seconds(now - connectedAtMs)
        val message = "set up in $total s (services $discovery s, ${services.size} services)"
        logLink(message)
        listener.onLog(address, message)
    }

    private fun seconds(ms: Long): String = "%.1f".format(Locale.ROOT, ms / 1000.0)

    /** A timestamped note about the link in the byte log (the comment lines have no time column). */
    private fun logLink(text: String) {
        val time = SimpleDateFormat("HH:mm:ss", Locale.ROOT).format(Date())
        byteLog?.comment("$time $address: $text")
    }

    private fun handleDisconnect(g: BluetoothGatt, status: Int) {
        handler.removeCallbacks(opTimeout)
        handler.removeCallbacks(retryStart)
        handler.removeCallbacks(discover)
        handler.removeCallbacks(watch)
        queue.clear()
        current = null
        timeoutsInARow = 0
        setUpDone = false
        g.close()
        if (gatt === g) gatt = null
        if (closed) return

        listener.onConnectionStateChanged(address, ConnectionState.RECONNECTING)
        if (status != BluetoothGatt.GATT_SUCCESS) {
            listener.onError(address, "Connection lost (status $status), reconnecting")
        }
        scheduleReconnect()
    }

    private fun scheduleReconnect() {
        handler.removeCallbacks(reconnect)
        // A device that connects but cannot be set up waits longer each time as well.
        val failures = maxOf(reconnectAttempts, check.failedSetUps - 1)
        val delay = minOf(MAX_RECONNECT_DELAY_MS, RECONNECT_BASE_DELAY_MS shl minOf(failures, 4))
        reconnectAttempts++
        handler.postDelayed(reconnect, delay)
    }

    private fun handleData(characteristic: UUID, data: ByteArray, direction: ByteLog.Direction) {
        byteLog?.append(address, characteristic, direction, data)
        if (characteristic == GattUuids.HEART_RATE_MEASUREMENT) check.onHeartRate(SystemClock.uptimeMillis())
        listener.onCharacteristicData(address, characteristic, data)
    }

    private val callback = object : BluetoothGattCallback() {
        override fun onConnectionStateChange(g: BluetoothGatt, status: Int, newState: Int) {
            handler.post {
                if (closed || g !== gatt) {
                    g.close() // a connection given up on (closed, or replaced by a reconnect)
                    return@post
                }
                if (newState == BluetoothProfile.STATE_CONNECTED && status == BluetoothGatt.GATT_SUCCESS) {
                    reconnectAttempts = 0
                    connectedAtMs = SystemClock.elapsedRealtime()
                    discoveredAtMs = connectedAtMs
                    setUpDone = false
                    priority = null
                    check.onConnected(SystemClock.uptimeMillis())
                    handler.removeCallbacks(watch)
                    handler.postDelayed(watch, WATCH_INTERVAL_MS)
                    listener.onConnectionStateChanged(address, ConnectionState.CONNECTED)
                    // Fast interval for the set-up (see wantedPriority); the update is done before discovery starts.
                    applyPriority(g)
                    // Short delay improves discovery reliability on some phones.
                    handler.postDelayed(discover, DISCOVERY_DELAY_MS)
                } else if (newState == BluetoothProfile.STATE_DISCONNECTED || status != BluetoothGatt.GATT_SUCCESS) {
                    handleDisconnect(g, status)
                }
            }
        }

        /**
         * The connection parameters Android and the device agreed on (after the priority request, or when the device
         * asks for others). Hidden in the SDK (API 26+) but called on most phones; declared without `override` for
         * that reason, kept by the consumer ProGuard rules.
         */
        @Suppress("unused")
        fun onConnectionUpdated(g: BluetoothGatt, interval: Int, latency: Int, timeout: Int, status: Int) {
            handler.post {
                if (closed || g !== gatt) return@post
                // Interval in units of 1.25 ms, supervision timeout in units of 10 ms.
                logLink(
                    "connection interval ${"%.2f".format(Locale.ROOT, interval * 1.25)} ms, latency $latency, " +
                        "timeout ${timeout * 10} ms" + if (status != BluetoothGatt.GATT_SUCCESS) " (status $status)" else "",
                )
            }
        }

        override fun onServicesDiscovered(g: BluetoothGatt, status: Int) {
            handler.post {
                if (closed || g !== gatt) return@post
                if (status == BluetoothGatt.GATT_SUCCESS) {
                    // "Success" can also come with an empty list (see LinkCheck).
                    val problem = check.problem(g.services.flatMap { it.characteristics }.map { it.uuid }.toSet())
                    if (problem == null) setUp(g) else setUpFailed(g, problem)
                } else {
                    listener.onError(address, "Service discovery failed (status $status)")
                    g.disconnect()
                }
            }
        }

        override fun onDescriptorWrite(g: BluetoothGatt, descriptor: BluetoothGattDescriptor, status: Int) {
            handler.post {
                if (g !== gatt || current !is Op.Subscribe) return@post
                if (status != BluetoothGatt.GATT_SUCCESS) {
                    listener.onError(
                        address,
                        "Subscribing to ${GattUuids.shortName(descriptor.characteristic.uuid)} failed (status $status)",
                    )
                }
                opDone()
            }
        }

        override fun onCharacteristicWrite(g: BluetoothGatt, characteristic: BluetoothGattCharacteristic, status: Int) {
            val uuid = characteristic.uuid
            handler.post {
                // A late answer to a write that already timed out (and was reported) must not end the next one.
                if (g !== gatt || !isCurrent(uuid, write = true)) return@post
                listener.onWriteResult(address, uuid, status == BluetoothGatt.GATT_SUCCESS)
                opDone()
            }
        }

        // Android 13+
        override fun onCharacteristicRead(
            g: BluetoothGatt,
            characteristic: BluetoothGattCharacteristic,
            value: ByteArray,
            status: Int,
        ) {
            val uuid = characteristic.uuid
            val copy = value.copyOf()
            handler.post {
                if (g !== gatt || !isCurrent(uuid, write = false)) return@post
                if (status == BluetoothGatt.GATT_SUCCESS) handleData(uuid, copy, ByteLog.Direction.READ)
                opDone()
            }
        }

        // Android 10–12
        @Deprecated("Deprecated in API 33")
        override fun onCharacteristicRead(g: BluetoothGatt, characteristic: BluetoothGattCharacteristic, status: Int) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) return
            val uuid = characteristic.uuid
            @Suppress("DEPRECATION")
            val copy = characteristic.value?.copyOf() ?: ByteArray(0)
            handler.post {
                if (g !== gatt || !isCurrent(uuid, write = false)) return@post
                if (status == BluetoothGatt.GATT_SUCCESS) handleData(uuid, copy, ByteLog.Direction.READ)
                opDone()
            }
        }

        // Android 13+
        override fun onCharacteristicChanged(
            g: BluetoothGatt,
            characteristic: BluetoothGattCharacteristic,
            value: ByteArray,
        ) {
            val uuid = characteristic.uuid
            val copy = value.copyOf()
            handler.post { handleData(uuid, copy, ByteLog.Direction.NOTIFY) }
        }

        // Android 10–12
        @Deprecated("Deprecated in API 33")
        override fun onCharacteristicChanged(g: BluetoothGatt, characteristic: BluetoothGattCharacteristic) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) return
            val uuid = characteristic.uuid
            @Suppress("DEPRECATION")
            val copy = characteristic.value?.copyOf() ?: ByteArray(0)
            handler.post { handleData(uuid, copy, ByteLog.Direction.NOTIFY) }
        }
    }

    private companion object {
        const val OP_TIMEOUT_MS = 5_000L
        const val START_RETRY_DELAY_MS = 100L
        const val MAX_START_ATTEMPTS = 20
        const val MAX_TIMEOUTS_IN_A_ROW = 2
        const val DIRECT_ATTEMPTS = 2
        const val DISCOVERY_DELAY_MS = 300L
        const val RECONNECT_BASE_DELAY_MS = 2_000L
        const val MAX_RECONNECT_DELAY_MS = 30_000L
        const val WATCH_INTERVAL_MS = 5_000L
    }
}
