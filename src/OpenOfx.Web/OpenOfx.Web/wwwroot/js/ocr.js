let pdfJsLibPromise = null;
let tesseractPromise = null;

async function loadPdfJs() {
    if (!pdfJsLibPromise) {
        pdfJsLibPromise = import("https://cdn.jsdelivr.net/npm/pdfjs-dist@4.8.69/build/pdf.min.mjs").then((lib) => {
            lib.GlobalWorkerOptions.workerSrc = "https://cdn.jsdelivr.net/npm/pdfjs-dist@4.8.69/build/pdf.worker.min.mjs";
            return lib;
        });
    }
    return pdfJsLibPromise;
}

async function loadTesseract() {
    if (!tesseractPromise) {
        tesseractPromise = new Promise((resolve, reject) => {
            if (window.Tesseract) return resolve(window.Tesseract);
            const script = document.createElement("script");
            script.src = "https://cdn.jsdelivr.net/npm/tesseract.js@5/dist/tesseract.min.js";
            script.onload = () => resolve(window.Tesseract);
            script.onerror = () => reject(new Error("Falha ao carregar Tesseract.js para OCR local."));
            document.head.appendChild(script);
        });
    }
    return tesseractPromise;
}

window.openOfxRunBrowserOcr = async (pdfBytes, password) => {
    const [pdfjsLib, Tesseract] = await Promise.all([loadPdfJs(), loadTesseract()]);

    const loadingTask = pdfjsLib.getDocument({
        data: new Uint8Array(pdfBytes),
        password: password || undefined
    });
    const pdf = await loadingTask.promise;
    const worker = await Tesseract.createWorker("por");
    await worker.setParameters({ tessedit_pageseg_mode: "6" });

    try {
        const pages = [];
        const scale = 3.5;

        for (let p = 1; p <= pdf.numPages; p++) {
            const page = await pdf.getPage(p);
            const viewport = page.getViewport({ scale });
            const canvas = document.createElement("canvas");
            canvas.width = Math.ceil(viewport.width);
            canvas.height = Math.ceil(viewport.height);
            const ctx = canvas.getContext("2d", { willReadFrequently: true });
            ctx.fillStyle = "#ffffff";
            ctx.fillRect(0, 0, canvas.width, canvas.height);

            await page.render({ canvasContext: ctx, viewport }).promise;
            const { data } = await worker.recognize(canvas);

            const pageHeight = viewport.height / scale;
            const pageWidth = viewport.width / scale;
            const lines = [];

            for (const line of (data.lines || [])) {
                const words = (line.words || [])
                    .filter(w => w.text && w.text.trim().length > 0)
                    .map(w => ({
                        text: w.text.trim(),
                        left: w.bbox.x0 / scale,
                        right: w.bbox.x1 / scale,
                        bottom: pageHeight - (w.bbox.y1 / scale),
                        top: pageHeight - (w.bbox.y0 / scale)
                    }));

                if (words.length > 0) {
                    words.sort((a, b) => a.left - b.left);
                    lines.push({
                        pageNumber: p,
                        y: words[0].bottom,
                        words
                    });
                }
            }

            lines.sort((a, b) => b.y - a.y);
            pages.push({ pageNumber: p, width: pageWidth, height: pageHeight, lines });
        }

        return { pages };
    } finally {
        await worker.terminate();
    }
};
