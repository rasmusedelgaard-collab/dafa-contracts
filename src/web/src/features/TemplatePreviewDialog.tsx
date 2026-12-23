// "Preview" on a template: a window with the finished Word document, page by page, as it looks
// when it is made from the template. The API fills it with example values.
import { useQuery } from '@tanstack/react-query';
import { qk, useApi } from '../app/context';
import type { Template } from '../api/types';
import { Button, ErrorState, Modal, Skeleton } from '../components';
import { DocxFrame } from '../components/DocxFrame';

export function TemplatePreviewDialog({ template, onClose, onUse, disabled }: { template: Template; onClose: () => void; onUse: () => void; disabled?: boolean }) {
  const api = useApi();
  const doc = useQuery({
    queryKey: [...qk.templates, 'preview-document', template.id, template.updatedAt],
    queryFn: async () => {
      // The Word reader is only downloaded when somebody opens a preview.
      const [file, { docxSrcDoc }] = await Promise.all([api.getTemplatePreviewDocument(template.id), import('../lib/docxPreview')]);
      return docxSrcDoc(file.blob);
    },
    staleTime: 60_000,
  });
  return (
    <Modal
      wide
      title={template.name}
      subtitle="This is how the finished Word document looks. The names, dates and amounts are examples; your own details replace them."
      onClose={onClose}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>Close</Button>
          <Button variant="primary" disabled={disabled} onClick={onUse}>
            Use this template
          </Button>
        </>
      }
    >
      {doc.isError ? (
        <ErrorState text="The preview could not be shown." onRetry={() => void doc.refetch()} />
      ) : doc.data ? (
        <DocxFrame srcDoc={doc.data} title={`Preview of ${template.name}`} onEscape={onClose} />
      ) : (
        <div role="status" aria-label="Loading the preview">
          <Skeleton height={420} radius={12} />
        </div>
      )}
    </Modal>
  );
}
