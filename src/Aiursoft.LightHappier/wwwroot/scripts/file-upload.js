import Uploader from './uploader.js';

function initFileUploads() {
    document.querySelectorAll('[data-file-upload]').forEach(function (container) {
        if (container.dataset.uploaderInitialized === 'true') {
            return;
        }
        container.dataset.uploaderInitialized = 'true';

        const fileInputEl = container.querySelector('input[type="file"]');
        const progressEl = container.querySelector('.progress');
        const progressbarEl = container.querySelector('.progress-bar');
        const addressInputEl = container.querySelector('input:not([type="file"])');
        const loc = container.querySelector('[data-upload-localization]');

        if (!fileInputEl || !progressEl || !progressbarEl || !addressInputEl) {
            return;
        }

        const sizeInMb = Number(container.dataset.sizeInMb || '0');
        const validExtensions = (container.dataset.validExtensions || '').split(' ').filter(Boolean);
        const uploadUrl = container.dataset.uploadUrl || '';

        const dropifyOptions = loc ? {
            messages: {
                'default': loc.dataset.msgDefault || '',
                'replace': loc.dataset.msgReplace || '',
                'remove': loc.dataset.msgRemove || '',
                'error': loc.dataset.msgError || ''
            },
            error: {
                'fileSize': loc.dataset.errFileSize || '',
                'minWidth': loc.dataset.errMinWidth || '',
                'maxWidth': loc.dataset.errMaxWidth || '',
                'minHeight': loc.dataset.errMinHeight || '',
                'maxHeight': loc.dataset.errMaxHeight || '',
                'imageFormat': loc.dataset.errImageFormat || '',
                'fileExtension': loc.dataset.errFileExtension || ''
            }
        } : {};

        new Uploader({
            fileInput: $(fileInputEl),
            progress: $(progressEl),
            progressbar: $(progressbarEl),
            addressInput: $(addressInputEl),
            sizeInMb: sizeInMb,
            validExtensions: validExtensions,
            uploadUrl: uploadUrl
        }).init(dropifyOptions);
    });
}

if (document.readyState === 'complete') {
    initFileUploads();
} else {
    window.addEventListener('load', initFileUploads);
}
