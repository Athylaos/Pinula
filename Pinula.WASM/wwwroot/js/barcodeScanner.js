const scanIntervalMs = 120;
const requiredReads = 3;
const capabilityAttempts = 10;
const capabilityDelayMs = 100;
const cameraStorageKey = "scannerCameraId";
let session = null;

export async function start(video, dotNet) {
    stop();
    const current = session = { stream: null, timer: 0 };

    if (!navigator.mediaDevices?.getUserMedia) return "unavailable";

    try {
        const stream = await openPreferredCamera();
        if (session !== current) {
            stopStream(stream);
            return "stopped";
        }

        current.stream = stream;
        video.srcObject = stream;
        await video.play();

        const read = await createReader();
        if (session === current) scan(video, dotNet, read, current);
        return "ready";
    } catch (error) {
        if (session !== current) return "stopped";
        console.warn("Barcode scanner failed", error);
        stop();
        return error.name === "NotAllowedError" ? "denied" : "unavailable";
    }
}

export async function prepareCamera(video) {
    const current = session;
    if (!current?.stream) return false;

    let capabilities = await readCapabilities(current.stream);
    if (session !== current) return false;

    if (capabilities.focusMode && !hasAutofocus(capabilities)) {
        capabilities = await switchToAutofocus(video, current, capabilities);
        if (session !== current) return false;
    }

    if (hasAutofocus(capabilities))
        await getTrack(current).applyConstraints({ advanced: [{ focusMode: "continuous" }] }).catch(() => { });

    return session === current && capabilities.torch === true;
}

async function switchToAutofocus(video, current, capabilities) {
    const originalId = getTrack(current).getSettings().deviceId;
    const cameras = (await navigator.mediaDevices.enumerateDevices())
        .filter(device => device.kind === "videoinput" && device.deviceId !== originalId && /back|rear|environment/i.test(device.label))
        .sort((a, b) => a.label.localeCompare(b.label, undefined, { numeric: true }));

    let best = { id: originalId, capabilities };
    for (const camera of cameras) {
        const found = await useCamera(video, current, camera.deviceId);
        if (session !== current) return {};
        if (!found || !hasAutofocus(found)) continue;

        if (!hasAutofocus(best.capabilities) || found.torch) best = { id: camera.deviceId, capabilities: found };
        if (found.torch) break;
    }

    if (current.stream === null || getTrack(current).getSettings().deviceId !== best.id)
        best.capabilities = await useCamera(video, current, best.id) ?? {};
    if (hasAutofocus(best.capabilities)) rememberCamera(best.id);

    return best.capabilities;
}

async function useCamera(video, current, deviceId) {
    stopStream(current.stream);
    current.stream = null;

    try {
        const stream = await openCamera({ deviceId: { exact: deviceId } });
        if (session !== current) {
            stopStream(stream);
            return null;
        }

        current.stream = stream;
        video.srcObject = stream;
        await video.play();
        return await readCapabilities(stream);
    } catch {
        return null;
    }
}

async function openPreferredCamera() {
    const rememberedId = readRememberedCamera();
    if (rememberedId) {
        try {
            return await openCamera({ deviceId: { exact: rememberedId } });
        } catch (error) {
            if (error.name === "NotAllowedError") throw error;
        }
    }

    return openCamera({ facingMode: { ideal: "environment" } });
}

function openCamera(source) {
    return navigator.mediaDevices.getUserMedia({
        audio: false,
        video: { ...source, width: { ideal: 1280 }, height: { ideal: 720 }, frameRate: { ideal: 30 } }
    });
}

async function readCapabilities(stream) {
    const track = stream.getVideoTracks()[0];
    let capabilities = {};
    for (let attempt = 0; attempt < capabilityAttempts; attempt++) {
        capabilities = track.getCapabilities?.() ?? {};
        if (capabilities.focusMode || capabilities.torch || track.readyState === "ended") break;
        await new Promise(resolve => setTimeout(resolve, capabilityDelayMs));
    }

    return capabilities;
}

function hasAutofocus(capabilities) {
    return capabilities.focusMode?.includes("continuous") === true;
}

function getTrack(current) {
    return current.stream.getVideoTracks()[0];
}

function readRememberedCamera() {
    try {
        return localStorage.getItem(cameraStorageKey);
    } catch {
        return null;
    }
}

function rememberCamera(deviceId) {
    try {
        localStorage.setItem(cameraStorageKey, deviceId);
    } catch { }
}

export async function setTorch(enabled) {
    const track = session?.stream?.getVideoTracks()[0];
    if (!track) return false;

    try {
        await track.applyConstraints({ advanced: [{ torch: enabled }] });
        return enabled;
    } catch {
        return false;
    }
}

export function stop() {
    if (!session) return;
    clearTimeout(session.timer);
    stopStream(session.stream);
    session = null;
}

function stopStream(stream) {
    stream?.getTracks().forEach(track => track.stop());
}

function scan(video, dotNet, read, current) {
    let previous = null;
    let reads = 0;

    const tick = async () => {
        const code = await read(video).catch(() => null);
        if (session !== current) return;

        if (code) {
            reads = code === previous ? reads + 1 : 1;
            previous = code;
        }

        if (reads === requiredReads) {
            stop();
            navigator.vibrate?.(60);
            await dotNet.invokeMethodAsync("OnBarcodeRead", previous);
            return;
        }

        current.timer = setTimeout(tick, scanIntervalMs);
    };

    tick();
}

async function createReader() {
    const formats = ["ean_13", "ean_8", "upc_a"];
    if ("BarcodeDetector" in window) {
        const supported = await BarcodeDetector.getSupportedFormats();
        if (formats.every(format => supported.includes(format))) {
            const detector = new BarcodeDetector({ formats });
            return async video => (await detector.detect(video))[0]?.rawValue;
        }
    }

    const zxing = await loadZxing();
    const canvas = document.createElement("canvas");
    const context = canvas.getContext("2d", { willReadFrequently: true });

    return async video => {
        const scale = Math.min(video.videoWidth / video.clientWidth, video.videoHeight / video.clientHeight);
        const width = canvas.width = Math.round(video.clientWidth * scale);
        const height = canvas.height = Math.round(video.clientHeight * scale);
        context.drawImage(video, (video.videoWidth - width) / 2, (video.videoHeight - height) / 2, width, height, 0, 0, width, height);
        const results = await zxing.readBarcodes(context.getImageData(0, 0, canvas.width, canvas.height), {
            formats: ["EAN13", "EAN8", "UPCA"],
            maxNumberOfSymbols: 1
        });
        return results.find(result => result.isValid)?.text;
    };
}

let zxingLoading = null;

function loadZxing() {
    return zxingLoading ??= new Promise((resolve, reject) => {
        const root = new URL("../lib/zxing-wasm/", import.meta.url);
        const script = document.createElement("script");
        script.src = new URL("zxing_reader.js", root).href;
        script.onerror = () => {
            zxingLoading = null;
            script.remove();
            reject(new Error("The barcode reader could not be loaded."));
        };
        script.onload = () => {
            ZXingWASM.prepareZXingModule({ overrides: { locateFile: file => new URL(file, root).href } });
            resolve(ZXingWASM);
        };
        document.head.append(script);
    });
}
