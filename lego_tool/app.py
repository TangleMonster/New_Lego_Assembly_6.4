"""
app.py  –  LEGO Assembly Steps Converter
Local web tool: upload DAE + PDF → download GLB (Unity-ready)
"""

import os
import uuid
import time
import threading
from pathlib import Path
from flask import Flask, request, jsonify, send_file, render_template

from converter import convert, convert_io
from rag_builder import build_rag_store, HAS_PYMUPDF

app = Flask(__name__)
app.config['MAX_CONTENT_LENGTH'] = 200 * 1024 * 1024  # 200 MB

UPLOAD_DIR = Path('uploads')
OUTPUT_DIR = Path('outputs')
UPLOAD_DIR.mkdir(exist_ok=True)
OUTPUT_DIR.mkdir(exist_ok=True)

# In-memory job store  {job_id: {status, message, output_path, created_at}}
jobs = {}
jobs_lock = threading.Lock()

# RAG job store  {job_id: {status, message, current, total, output_path, created_at}}
rag_jobs = {}
rag_jobs_lock = threading.Lock()


def _cleanup_old_files(max_age_sec=3600):
    """Delete jobs and files older than max_age_sec."""
    now = time.time()
    to_delete = []
    with jobs_lock:
        for jid, job in jobs.items():
            if now - job.get('created_at', now) > max_age_sec:
                to_delete.append(jid)
        for jid in to_delete:
            job = jobs.pop(jid)
            for key in ('dae_path', 'io_path', 'output_path'):
                p = job.get(key)
                if p and Path(p).exists():
                    Path(p).unlink(missing_ok=True)


def _run_conversion(job_id: str):
    with jobs_lock:
        job = jobs[job_id]

    try:
        with jobs_lock:
            jobs[job_id]['status'] = 'running'
            jobs[job_id]['message'] = 'Converting…'

        output_path = str(OUTPUT_DIR / f"{job_id}.glb")
        convert_io(
            dae_path=job['dae_path'],
            io_path=job['io_path'],
            output_path=output_path,
            scene_name=job.get('scene_name') or None,
            scale=job.get('scale', 0.04),
            model_size=job.get('model_size'),
        )
        with jobs_lock:
            jobs[job_id]['status'] = 'done'
            jobs[job_id]['output_path'] = output_path
            jobs[job_id]['message'] = 'Conversion complete!'

    except Exception as e:
        with jobs_lock:
            jobs[job_id]['status'] = 'error'
            jobs[job_id]['message'] = str(e)
    finally:
        # clean up uploads
        for key in ('dae_path', 'io_path'):
            p = job.get(key)
            if p and Path(p).exists():
                Path(p).unlink(missing_ok=True)


# ─── Routes ───────────────────────────────────

@app.route('/')
def index():
    return render_template('index.html')


@app.route('/upload', methods=['POST'])
def upload():
    """Receive DAE + Studio .io, start background conversion, return job_id."""
    _cleanup_old_files()

    if 'dae' not in request.files or 'io' not in request.files:
        return jsonify({'error': 'Please upload both a .dae file and a Studio .io file.'}), 400

    dae_file = request.files['dae']
    io_file = request.files['io']

    if not dae_file.filename.lower().endswith('.dae'):
        return jsonify({'error': 'First file must be a .dae file.'}), 400
    if not io_file.filename.lower().endswith(('.io', '.ldr')):
        return jsonify({'error': 'Second file must be a Studio .io (or .ldr) file.'}), 400

    job_id = str(uuid.uuid4())
    dae_path = str(UPLOAD_DIR / f"{job_id}.dae")
    io_path = str(UPLOAD_DIR / f"{job_id}.io")
    dae_file.save(dae_path)
    io_file.save(io_path)

    scene_name = request.form.get('scene_name', '').strip()  # blank → use model name from .io

    # size control: explicit longest-side in metres wins; else metres-per-LDU scale
    def _to_float(name):
        v = request.form.get(name, '').strip()
        try:
            return float(v) if v else None
        except ValueError:
            return None
    model_size = _to_float('model_size')
    scale = _to_float('scale') or 0.04

    with jobs_lock:
        jobs[job_id] = {
            'status': 'queued',
            'message': 'Queued…',
            'dae_path': dae_path,
            'io_path': io_path,
            'output_path': None,
            'scene_name': scene_name,
            'scale': scale,
            'model_size': model_size,
            'created_at': time.time(),
            'filename': Path(dae_file.filename).stem + '_steps.glb',
        }

    t = threading.Thread(target=_run_conversion, args=(job_id,), daemon=True)
    t.start()

    return jsonify({'job_id': job_id})


@app.route('/status/<job_id>')
def status(job_id):
    with jobs_lock:
        job = jobs.get(job_id)
    if job is None:
        return jsonify({'error': 'Unknown job'}), 404
    return jsonify({
        'status': job['status'],
        'message': job['message'],
    })


@app.route('/download/<job_id>')
def download(job_id):
    with jobs_lock:
        job = jobs.get(job_id)
    if job is None or job['status'] != 'done':
        return jsonify({'error': 'File not ready'}), 404
    output_path = job['output_path']
    if not output_path or not Path(output_path).exists():
        return jsonify({'error': 'Output file missing'}), 500
    return send_file(
        output_path,
        as_attachment=True,
        download_name=job.get('filename', 'assembly_steps.glb'),
        mimetype='model/gltf-binary',
    )


def _run_rag_generation(job_id: str, pdf_path: str, api_key: str):
    output_path = str(OUTPUT_DIR / f"{job_id}_rag.json")

    def on_progress(current, total, status):
        with rag_jobs_lock:
            rag_jobs[job_id]['current'] = current
            rag_jobs[job_id]['total'] = total
            rag_jobs[job_id]['message'] = f'Step {current}/{total} done ({status})'

    try:
        with rag_jobs_lock:
            rag_jobs[job_id]['status'] = 'running'
            rag_jobs[job_id]['message'] = 'Starting…'

        build_rag_store(
            pdf_path=pdf_path,
            output_path=output_path,
            api_key=api_key,
            progress_callback=on_progress,
        )

        with rag_jobs_lock:
            rag_jobs[job_id]['status'] = 'done'
            rag_jobs[job_id]['output_path'] = output_path
            rag_jobs[job_id]['message'] = 'Generation complete!'

    except Exception as e:
        with rag_jobs_lock:
            rag_jobs[job_id]['status'] = 'error'
            rag_jobs[job_id]['message'] = str(e)
    finally:
        if Path(pdf_path).exists():
            Path(pdf_path).unlink(missing_ok=True)


@app.route('/rag/generate', methods=['POST'])
def rag_generate():
    if not HAS_PYMUPDF:
        return jsonify({'error': 'PyMuPDF is not installed. Run: pip install pymupdf'}), 500

    if 'pdf' not in request.files:
        return jsonify({'error': 'Please upload a PDF file.'}), 400

    pdf_file = request.files['pdf']
    if not pdf_file.filename.lower().endswith('.pdf'):
        return jsonify({'error': 'File must be a .pdf'}), 400

    api_key = request.form.get('api_key', '').strip()
    if not api_key:
        return jsonify({'error': 'Claude API key is required.'}), 400

    job_id = str(uuid.uuid4())
    pdf_path = str(UPLOAD_DIR / f"{job_id}_rag.pdf")
    pdf_file.save(pdf_path)

    with rag_jobs_lock:
        rag_jobs[job_id] = {
            'status': 'queued',
            'message': 'Queued…',
            'current': 0,
            'total': 0,
            'output_path': None,
            'created_at': time.time(),
        }

    t = threading.Thread(target=_run_rag_generation, args=(job_id, pdf_path, api_key), daemon=True)
    t.start()

    return jsonify({'job_id': job_id})


@app.route('/rag/status/<job_id>')
def rag_status(job_id):
    with rag_jobs_lock:
        job = rag_jobs.get(job_id)
    if job is None:
        return jsonify({'error': 'Unknown job'}), 404
    return jsonify({
        'status':  job['status'],
        'message': job['message'],
        'current': job['current'],
        'total':   job['total'],
    })


@app.route('/rag/download/<job_id>')
def rag_download(job_id):
    with rag_jobs_lock:
        job = rag_jobs.get(job_id)
    if job is None or job['status'] != 'done':
        return jsonify({'error': 'File not ready'}), 404
    output_path = job['output_path']
    if not output_path or not Path(output_path).exists():
        return jsonify({'error': 'Output file missing'}), 500
    return send_file(
        output_path,
        as_attachment=True,
        download_name='rag_store.json',
        mimetype='application/json',
    )


if __name__ == '__main__':
    print("=" * 50)
    print("  LEGO Assembly Steps Converter")
    print("  Open http://localhost:5000 in your browser")
    print("=" * 50)
    app.run(host='0.0.0.0', port=5000, debug=False)
