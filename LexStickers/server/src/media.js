import { spawn } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import fsp from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import ffmpegStatic from 'ffmpeg-static';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const SERVER_ROOT = path.resolve(__dirname, '..');
export const DATA_DIR = path.join(SERVER_ROOT, 'data');
export const SOURCES_DIR = path.join(DATA_DIR, 'sources');
export const OUTPUTS_DIR = path.join(DATA_DIR, 'outputs');

const FFMPEG_BIN = process.env.FFMPEG_PATH || ffmpegStatic || 'ffmpeg';

const MAX_VIDEO_DURATION = 10.0;
const MIN_DURATION = 0.5;
const MAX_WEBP_ANIMATED_BYTES = 490 * 1024;
const MAX_WEBP_STATIC_BYTES = 98 * 1024;
const MAX_CONCURRENT_BUILDS = 1;
const JOB_TTL_MS = 30 * 60 * 1000;

let activeBuilds = 0;
const buildWaitQueue = [];
const buildJobs = new Map();

function pruneBuildJobs() {
  const now = Date.now();
  for (const [id, job] of buildJobs.entries()) {
    if (now - job.updatedAt > JOB_TTL_MS && (job.status === 'done' || job.status === 'error')) {
      buildJobs.delete(id);
    }
  }
  while (buildJobs.size > 40) {
    const oldestKey = buildJobs.keys().next().value;
    if (!oldestKey) break;
    buildJobs.delete(oldestKey);
  }
}

async function withBuildSlot(taskFn) {
  if (activeBuilds >= MAX_CONCURRENT_BUILDS) {
    await new Promise((resolve) => buildWaitQueue.push(resolve));
  }
  activeBuilds += 1;
  try {
    return await taskFn();
  } finally {
    activeBuilds = Math.max(0, activeBuilds - 1);
    const next = buildWaitQueue.shift();
    if (next) next();
  }
}

export function assertValidId(value, label = 'Identificador') {
  const s = String(value || '').trim();
  if (!/^[a-zA-Z0-9_-]{8,64}$/.test(s)) {
    throw new Error(`${label} inválido.`);
  }
  return s;
}

export function resolveSafeInside(baseDir, ...segments) {
  const root = path.resolve(baseDir);
  const target = path.resolve(root, ...segments);
  if (target !== root && !target.startsWith(root + path.sep)) {
    throw new Error('Ruta fuera de alcance permitido.');
  }
  return target;
}

export async function ensureMediaDirs() {
  await Promise.all([
    fsp.mkdir(SOURCES_DIR, { recursive: true }),
    fsp.mkdir(OUTPUTS_DIR, { recursive: true }),
  ]);
}

export async function cleanupExpiredMediaDirs(ttlMs = 20 * 60 * 1000) {
  const now = Date.now();
  for (const baseDir of [SOURCES_DIR, OUTPUTS_DIR]) {
    let sessions;
    try {
      sessions = await fsp.readdir(baseDir, { withFileTypes: true });
    } catch {
      continue;
    }

    for (const sEntry of sessions) {
      if (!sEntry.isDirectory()) continue;
      const sessionDir = path.join(baseDir, sEntry.name);
      let children;
      try {
        children = await fsp.readdir(sessionDir, { withFileTypes: true });
      } catch {
        continue;
      }

      for (const child of children) {
        const childPath = path.join(sessionDir, child.name);
        try {
          const stat = await fsp.stat(childPath);
          if (now - stat.mtimeMs > ttlMs) {
            await fsp.rm(childPath, { recursive: true, force: true });
          }
        } catch {
          // ignore
        }
      }

      try {
        const remaining = await fsp.readdir(sessionDir);
        if (remaining.length === 0) {
          const sStat = await fsp.stat(sessionDir);
          if (now - sStat.mtimeMs > ttlMs) {
            await fsp.rm(sessionDir, { recursive: true, force: true });
          }
        }
      } catch {
        // ignore
      }
    }
  }
}

function runProcess(bin, args, { timeoutMs = 50_000 } = {}) {
  const effectiveArgs =
    bin === FFMPEG_BIN && args.length >= 2 && !args.includes('-threads')
      ? [...args.slice(0, -1), '-threads', '1', args[args.length - 1]]
      : args;
  return new Promise((resolve, reject) => {
    const child = spawn(bin, effectiveArgs, { windowsHide: true });
    let stdout = '';
    let stderr = '';
    let settled = false;
    let killTimer = null;

    const finish = (err, val) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      if (killTimer) clearTimeout(killTimer);
      if (err) reject(err);
      else resolve(val);
    };

    const timer = setTimeout(() => {
      try {
        child.kill('SIGTERM');
      } catch {
        // ignore
      }
      killTimer = setTimeout(() => {
        try {
          child.kill('SIGKILL');
        } catch {
          // ignore
        }
      }, 600);
      finish(new Error(`El procesamiento con FFmpeg superó ${Math.round(timeoutMs / 1000)}s. Prueba con un tramo más corto.`));
    }, timeoutMs);

    child.stdout.on('data', (d) => {
      stdout += d.toString();
    });
    child.stderr.on('data', (d) => {
      stderr += d.toString();
    });
    child.on('error', (err) => {
      finish(err);
    });
    child.on('close', (code) => {
      if (code === 0) finish(null, { stdout, stderr });
      else finish(new Error(stderr.trim().split('\n').slice(-4).join(' ') || stdout.trim() || `Código de salida ${code}`));
    });
  });
}

export async function probeMediaWithFfmpeg(filePath) {
  // ffmpeg prints stream info to stderr even when exiting with 1 (no output specified)
  const info = await new Promise((resolve) => {
    const child = spawn(FFMPEG_BIN, ['-hide_banner', '-i', filePath], { windowsHide: true });
    let stderr = '';
    const timer = setTimeout(() => {
      try {
        child.kill('SIGKILL');
      } catch {
        // ignore
      }
      resolve(stderr);
    }, 10_000);
    child.stderr.on('data', (d) => {
      stderr += d.toString();
    });
    child.on('close', () => {
      clearTimeout(timer);
      resolve(stderr);
    });
    child.on('error', () => {
      clearTimeout(timer);
      resolve('');
    });
  });

  let duration = 0;
  const durMatch = info.match(/Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)/);
  if (durMatch) {
    duration = Number(durMatch[1]) * 3600 + Number(durMatch[2]) * 60 + Number(durMatch[3]);
  }

  let width = 0;
  let height = 0;
  const resMatch = info.match(/Video:.*?,\s*(\d{2,5})x(\d{2,5})/);
  if (resMatch) {
    width = Number(resMatch[1]);
    height = Number(resMatch[2]);
  }

  const rotMatch =
    info.match(/displaymatrix:\s*rotation of\s*(-?\d+(?:\.\d+)?)\s*degrees/i) ||
    info.match(/\brotate\s*:\s*(-?\d+)/i);
  if (rotMatch && width > 0 && height > 0) {
    const rot = Math.abs(Math.round(Number(rotMatch[1]))) % 360;
    if (rot === 90 || rot === 270) {
      [width, height] = [height, width];
    }
  }

  const hasAudio = /Stream #.*Audio:/i.test(info);
  const hasAlpha = /\b(rgba|bgra|yuva420p|pal8)\b/i.test(info) || /\.(png|gif|webp)$/i.test(filePath);
  const isImage = /\b(image2|png_pipe|mjpeg|webp_pipe)\b/i.test(info) || duration === 0;
  return { duration, width, height, hasAudio, hasAlpha, isImage };
}

export async function findSourceFile(sessionId, sourceId, prefixHint = '') {
  const safeSid = assertValidId(sessionId, 'Sesión');
  const safeId = assertValidId(sourceId, 'Archivo');
  const dir = resolveSafeInside(SOURCES_DIR, safeSid, safeId);
  const files = await fsp.readdir(dir);
  const picked = (prefixHint && files.find((f) => f.startsWith(prefixHint))) || files[0];
  if (!picked) throw new Error('Archivo fuente no encontrado.');
  return resolveSafeInside(dir, picked);
}

function buildCropFilter(crop, srcW, srcH, targetSide, scaleFlags = 'bilinear') {
  const safeW = Math.max(2, srcW || 512);
  const safeH = Math.max(2, srcH || 512);
  let cw = Math.round((crop?.size ?? 1) * Math.min(safeW, safeH));
  cw = Math.max(16, Math.min(cw, safeW, safeH));
  // Ensure even dimensions for YUV / H.264 compatibility
  cw = cw % 2 === 0 ? cw : cw - 1;
  let cx = Math.round((crop?.x ?? 0) * safeW);
  let cy = Math.round((crop?.y ?? 0) * safeH);
  cx = Math.max(0, Math.min(cx, safeW - cw));
  cy = Math.max(0, Math.min(cy, safeH - cw));
  return `crop=${cw}:${cw}:${cx}:${cy},scale=${targetSide}:${targetSide}:flags=${scaleFlags}`;
}

function chooseAnimatedWebpAttempts(durationSec) {
  if (durationSec <= 3.5) {
    return [
      { side: 512, fps: 14, q: 58 },
      { side: 384, fps: 12, q: 46 },
      { side: 256, fps: 10, q: 36 },
    ];
  }
  if (durationSec <= 6.5) {
    return [
      { side: 512, fps: 10, q: 50 },
      { side: 384, fps: 10, q: 42 },
      { side: 256, fps: 8, q: 32 },
    ];
  }
  return [
    { side: 384, fps: 9, q: 42 },
    { side: 320, fps: 8, q: 34 },
    { side: 256, fps: 7, q: 26 },
  ];
}

async function executeStickerBuild(
  {
    jobId,
    sessionId,
    sourceId,
    start = 0,
    duration = 5,
    maxDuration = MAX_VIDEO_DURATION,
    crop = { x: 0, y: 0, size: 1 },
    audioMode = 'none',
    audioId = null,
    audioStart = 0,
  },
  onProgress = null
) {
  const safeSid = assertValidId(sessionId, 'Sesión');
  const report = (stage, progress) => {
    if (onProgress) onProgress({ stage, progress });
  };

  report('Preparando archivo...', 12);
  await ensureMediaDirs();
  const sourcePath = await findSourceFile(safeSid, sourceId);
  const srcMeta = await probeMediaWithFfmpeg(sourcePath);

  const safeStart = Math.max(0, Number(start) || 0);
  const capDur = Math.min(MAX_VIDEO_DURATION, Math.max(MIN_DURATION, Number(maxDuration) || MAX_VIDEO_DURATION));
  let safeDur = Math.max(MIN_DURATION, Math.min(capDur, Number(duration) || 5));
  if (!srcMeta.isImage && srcMeta.duration > 0) {
    safeDur = Math.max(MIN_DURATION, Math.min(safeDur, Math.max(MIN_DURATION, srcMeta.duration - safeStart)));
  }

  let audioInputPath = null;
  let effectiveAudioStart = Math.max(0, Number(audioStart) || 0);
  if (audioMode !== 'none') {
    if (audioMode === 'original') {
      if (!srcMeta.hasAudio) {
        throw new Error('El video seleccionado no tiene pista de audio original. Elige "Subir audio", "Grabar voz" o "Sin sonido".');
      }
      audioInputPath = sourcePath;
      effectiveAudioStart = Number.isFinite(Number(audioStart)) ? Math.max(0, Number(audioStart)) : safeStart;
    } else if (audioId) {
      audioInputPath = await findSourceFile(safeSid, audioId);
    }
  }

  const outDir = resolveSafeInside(OUTPUTS_DIR, safeSid, jobId);
  await fsp.mkdir(outDir, { recursive: true });

  const webpPath = path.join(outDir, 'sticker.webp');
  const oggPath = path.join(outDir, 'audio.ogg');
  const jobMetaPath = path.join(outDir, 'job.json');

  const isAnimated = !srcMeta.isImage || /\.gif$/i.test(sourcePath);
  const pixFmt = srcMeta.hasAlpha ? 'yuva420p' : 'yuv420p';

  let finalSide = 512;
  let finalFps = isAnimated ? 12 : 1;

  report('Creando sticker WebP...', 32);

  if (!isAnimated) {
    const qualities = [82, 62, 44];
    const vf = `${buildCropFilter(crop, srcMeta.width, srcMeta.height, 512, 'lanczos')},format=${pixFmt}`;
    for (const q of qualities) {
      await runProcess(FFMPEG_BIN, [
        '-y',
        '-i',
        sourcePath,
        '-vf',
        vf,
        '-vcodec',
        'libwebp',
        '-lossless',
        '0',
        '-compression_level',
        '3',
        '-q:v',
        String(q),
        '-frames:v',
        '1',
        webpPath,
      ]);
      const stat = await fsp.stat(webpPath);
      if (stat.size <= MAX_WEBP_STATIC_BYTES) break;
    }
  } else {
    const attempts = chooseAnimatedWebpAttempts(safeDur);
    for (let i = 0; i < attempts.length; i += 1) {
      const step = attempts[i];
      report(`Optimizando WebP (${step.side}px · ${step.fps} fps)...`, 35 + i * 16);
      // Place fps filter FIRST so extra 30/60fps frames are dropped before scaling
      const vf = `fps=${step.fps},${buildCropFilter(crop, srcMeta.width, srcMeta.height, step.side, 'bilinear')},format=${pixFmt}`;
      await runProcess(FFMPEG_BIN, [
        '-y',
        '-ss',
        safeStart.toFixed(3),
        '-t',
        safeDur.toFixed(3),
        '-i',
        sourcePath,
        '-an',
        '-sn',
        '-dn',
        '-vf',
        vf,
        '-vcodec',
        'libwebp',
        '-loop',
        '0',
        '-preset',
        'default',
        '-compression_level',
        '2',
        '-q:v',
        String(step.q),
        webpPath,
      ]);
      finalSide = step.side;
      finalFps = step.fps;
      const stat = await fsp.stat(webpPath);
      if (stat.size <= MAX_WEBP_ANIMATED_BYTES) break;
    }
  }

  let hasOutputAudio = false;
  let audioBytes = 0;
  if (audioInputPath) {
    report('Codificando audio Opus para WhatsApp...', 82);
    await runProcess(FFMPEG_BIN, [
      '-y',
      '-ss',
      effectiveAudioStart.toFixed(3),
      '-t',
      safeDur.toFixed(3),
      '-i',
      audioInputPath,
      '-vn',
      '-sn',
      '-dn',
      '-ac',
      '1',
      '-ar',
      '48000',
      '-c:a',
      'libopus',
      '-b:a',
      '24k',
      '-vbr',
      'on',
      oggPath,
    ]);
    const aStat = await fsp.stat(oggPath);
    hasOutputAudio = aStat.size > 0;
    audioBytes = aStat.size;
  }

  await fsp.writeFile(
    jobMetaPath,
    JSON.stringify({
      sourcePath,
      isAnimated,
      duration: Number(safeDur.toFixed(2)),
      start: safeStart,
      crop,
      srcWidth: srcMeta.width,
      srcHeight: srcMeta.height,
      hasAudio: hasOutputAudio,
    }),
    'utf8'
  );

  const webpStat = await fsp.stat(webpPath);
  report('¡Sticker listo!', 100);

  return {
    jobId,
    isAnimated,
    duration: Number(safeDur.toFixed(2)),
    side: finalSide,
    fps: finalFps,
    webpBytes: webpStat.size,
    audioBytes,
    mp4Bytes: 0,
    hasAudio: hasOutputAudio,
    files: {
      webp: `/api/stickers/file/${safeSid}/${jobId}/sticker.webp`,
      ogg: hasOutputAudio ? `/api/stickers/file/${safeSid}/${jobId}/audio.ogg` : null,
      mp4: `/api/stickers/file/${safeSid}/${jobId}/clip.mp4`,
    },
  };
}

export async function ensureClipMp4ForJob(sessionId, jobId) {
  const safeSid = assertValidId(sessionId, 'Sesión');
  const safeJobId = assertValidId(jobId, 'Sticker');
  const outDir = resolveSafeInside(OUTPUTS_DIR, safeSid, safeJobId);
  const mp4Path = path.join(outDir, 'clip.mp4');
  if (fs.existsSync(mp4Path)) return mp4Path;

  const jobMetaPath = path.join(outDir, 'job.json');
  if (!fs.existsSync(jobMetaPath)) {
    throw new Error('Metadata del sticker expirada.');
  }
  const meta = JSON.parse(await fsp.readFile(jobMetaPath, 'utf8'));
  const oggPath = path.join(outDir, 'audio.ogg');
  const hasOgg = meta.hasAudio && fs.existsSync(oggPath);
  if (!fs.existsSync(meta.sourcePath)) {
    throw new Error('El archivo fuente original expiró. Vuelve a subirlo para exportar MP4.');
  }

  return withBuildSlot(async () => {
    if (fs.existsSync(mp4Path)) return mp4Path;
    const mp4Vf = `${buildCropFilter(meta.crop, meta.srcWidth, meta.srcHeight, 512, 'bilinear')},format=yuv420p`;
    if (!meta.isAnimated) {
      const inputs = hasOgg
        ? ['-y', '-loop', '1', '-t', Number(meta.duration).toFixed(3), '-i', meta.sourcePath, '-i', oggPath]
        : ['-y', '-loop', '1', '-t', Number(meta.duration).toFixed(3), '-i', meta.sourcePath];
      const args = hasOgg
        ? [...inputs, '-vf', mp4Vf, '-r', '15', '-c:v', 'libx264', '-preset', 'ultrafast', '-crf', '26', '-c:a', 'aac', '-b:a', '96k', '-shortest', '-movflags', '+faststart', mp4Path]
        : [...inputs, '-vf', mp4Vf, '-r', '15', '-c:v', 'libx264', '-preset', 'ultrafast', '-crf', '26', '-an', '-movflags', '+faststart', mp4Path];
      await runProcess(FFMPEG_BIN, args);
    } else {
      const args = hasOgg
        ? [
            '-y',
            '-ss',
            Number(meta.start || 0).toFixed(3),
            '-t',
            Number(meta.duration).toFixed(3),
            '-i',
            meta.sourcePath,
            '-i',
            oggPath,
            '-map',
            '0:v:0',
            '-map',
            '1:a:0',
            '-vf',
            mp4Vf,
            '-c:v',
            'libx264',
            '-preset',
            'ultrafast',
            '-crf',
            '26',
            '-c:a',
            'aac',
            '-b:a',
            '96k',
            '-shortest',
            '-movflags',
            '+faststart',
            mp4Path,
          ]
        : [
            '-y',
            '-ss',
            Number(meta.start || 0).toFixed(3),
            '-t',
            Number(meta.duration).toFixed(3),
            '-i',
            meta.sourcePath,
            '-vf',
            mp4Vf,
            '-c:v',
            'libx264',
            '-preset',
            'ultrafast',
            '-crf',
            '26',
            '-an',
            '-movflags',
            '+faststart',
            mp4Path,
          ];
      await runProcess(FFMPEG_BIN, args);
    }
    return mp4Path;
  });
}

export async function startStickerBuildJob(params) {
  pruneBuildJobs();
  const safeSid = assertValidId(params?.sessionId, 'Sesión');
  await ensureMediaDirs();
  await findSourceFile(safeSid, params?.sourceId);
  if (params?.audioMode !== 'none' && params?.audioMode !== 'original' && params?.audioId) {
    await findSourceFile(safeSid, params.audioId);
  }

  const jobId = crypto.randomUUID();
  const job = {
    jobId,
    sessionId: safeSid,
    status: 'queued',
    stage: 'En cola para procesar...',
    progress: 8,
    startedAt: Date.now(),
    updatedAt: Date.now(),
    result: null,
    error: null,
  };
  buildJobs.set(jobId, job);

  withBuildSlot(async () => {
    job.status = 'processing';
    job.stage = 'Iniciando FFmpeg...';
    job.progress = 10;
    job.updatedAt = Date.now();
    return executeStickerBuild(
      { ...params, sessionId: safeSid, jobId },
      ({ stage, progress }) => {
        job.stage = stage;
        job.progress = progress;
        job.updatedAt = Date.now();
      }
    );
  })
    .then((result) => {
      job.status = 'done';
      job.stage = '¡Sticker listo!';
      job.progress = 100;
      job.result = result;
      job.updatedAt = Date.now();
    })
    .catch((err) => {
      job.status = 'error';
      job.stage = 'Error al procesar';
      job.error = err?.message || 'Error generando el sticker.';
      job.updatedAt = Date.now();
    });

  return {
    jobId,
    status: job.status,
    stage: job.stage,
    progress: job.progress,
  };
}

export function getStickerBuildJob(sessionId, jobId) {
  const safeSid = assertValidId(sessionId, 'Sesión');
  const safeJobId = assertValidId(jobId, 'Sticker');
  const job = buildJobs.get(safeJobId);
  if (!job || job.sessionId !== safeSid) {
    return null;
  }
  return {
    jobId: job.jobId,
    status: job.status,
    stage: job.stage,
    progress: job.progress,
    elapsedMs: Date.now() - job.startedAt,
    result: job.result,
    error: job.error,
  };
}

export async function buildStickerPackage(params) {
  const jobId = crypto.randomUUID();
  return withBuildSlot(() => executeStickerBuild({ ...params, jobId }));
}
