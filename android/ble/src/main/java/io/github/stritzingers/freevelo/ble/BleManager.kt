package io.github.stritzingers.freevelo.ble

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothManager
import android.bluetooth.le.ScanCallback
import android.bluetooth.le.ScanResult
import android.bluetooth.le.ScanSettings
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Build
import android.os.Handler
import android.os.Looper
import java.util.UUID

/**
 * Entry point of the FreeVelo BLE library: scanning and managing several connections
 * (e.g. trainer + heart rate strap + power meter) at once.
 *
 * The caller must hold the Bluetooth runtime permissions before using it.
 * All [BleListener] callbacks are delivered on the main thread.
 */
@SuppressLint("MissingPermission")
class BleManager(
    context: Context,
    private val listener: BleListener,
    private val byteLog: ByteLog? = null,
) {
    private val appContext = context.applicationContext
    private val adapter: BluetoothAdapter? =
        (appContext.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager?)?.adapter
    private val handler = Handler(Looper.getMainLooper())
    private val connections = mutableMapOf<String, GattConnection>()
    private var scanning = false

    /**
     * Bluetooth switched off and on again (by the user or by the system): connections are dropped at once and
     * made again as soon as Bluetooth is back, instead of waiting for the next reconnect attempt.
     */
    private val adapterState = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            when (intent.getIntExtra(BluetoothAdapter.EXTRA_STATE, BluetoothAdapter.ERROR)) {
                BluetoothAdapter.STATE_TURNING_OFF, BluetoothAdapter.STATE_OFF -> {
                    scanning = false
                    connections.values.forEach { it.onBluetoothOff() }
                }
                BluetoothAdapter.STATE_ON -> connections.values.forEach { it.onBluetoothOn() }
            }
        }
    }

    init {
        val filter = IntentFilter(BluetoothAdapter.ACTION_STATE_CHANGED)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            appContext.registerReceiver(adapterState, filter, null, handler, Context.RECEIVER_NOT_EXPORTED)
        } else {
            appContext.registerReceiver(adapterState, filter, null, handler)
        }
    }

    /** When true (default), scan results that are not fitness devices are dropped. */
    var fitnessDevicesOnly: Boolean = true

    private val scanCallback = object : ScanCallback() {
        override fun onScanResult(callbackType: Int, result: ScanResult) {
            val record = result.scanRecord
            val services = record?.serviceUuids?.map { it.uuid }?.toSet() ?: emptySet()
            val name = result.device.name ?: record?.deviceName
            val device = ScannedDevice(result.device.address, name, result.rssi, services)
            if (fitnessDevicesOnly && !device.isFitnessDevice) return
            handler.post { listener.onScanResult(device) }
        }

        override fun onScanFailed(errorCode: Int) {
            scanning = false
            handler.post { listener.onError(null, "Scan failed (error $errorCode)") }
        }
    }

    val isBluetoothAvailable: Boolean get() = adapter != null

    val isBluetoothEnabled: Boolean get() = adapter?.isEnabled == true

    val isScanning: Boolean get() = scanning

    /**
     * [lowLatency]: scan all the time (fast, for the devices page). Otherwise a balanced duty cycle, used for the
     * automatic searches during a ride: a phone scanning flat out has little radio time left for the links it
     * already has, and the trainer's or heart rate strap's connection suffers.
     */
    fun startScan(lowLatency: Boolean = true) {
        if (scanning) return
        val scanner = adapter?.bluetoothLeScanner
        if (scanner == null || !isBluetoothEnabled) {
            listener.onError(null, "Bluetooth is not available or switched off")
            return
        }
        val settings = ScanSettings.Builder()
            .setScanMode(if (lowLatency) ScanSettings.SCAN_MODE_LOW_LATENCY else ScanSettings.SCAN_MODE_BALANCED)
            .build()
        // No filter: some trainers do not advertise all their services.
        scanner.startScan(null, settings, scanCallback)
        scanning = true
    }

    fun stopScan() {
        if (!scanning) return
        scanning = false
        if (isBluetoothEnabled) {
            adapter?.bluetoothLeScanner?.stopScan(scanCallback)
        }
    }

    fun connect(address: String) {
        if (connections.containsKey(address)) return
        val device = adapter?.getRemoteDevice(address) ?: run {
            listener.onError(address, "Bluetooth not available")
            return
        }
        val connection = GattConnection(appContext, device, listener, byteLog, handler)
        connections[address] = connection
        connection.connect()
    }

    fun disconnect(address: String) {
        connections.remove(address)?.close()
    }

    fun disconnectAll() {
        connections.values.forEach { it.close() }
        connections.clear()
    }

    /** Disconnects everything and stops listening for Bluetooth on/off. */
    fun release() {
        stopScan()
        disconnectAll()
        try {
            appContext.unregisterReceiver(adapterState)
        } catch (e: IllegalArgumentException) {
            // not registered
        }
    }

    fun isConnected(address: String): Boolean = connections.containsKey(address)

    /** Queues a write; returns false if the device or characteristic is not available. */
    fun write(address: String, characteristic: UUID, data: ByteArray): Boolean =
        connections[address]?.write(characteristic, data) ?: false

    /** Queues a read; the value arrives via [BleListener.onCharacteristicData]. */
    fun read(address: String, characteristic: UUID): Boolean =
        connections[address]?.read(characteristic) ?: false
}
