import { createContext, useContext, type ReactNode } from 'react';
import { Button, Modal } from '../../components';

/** The settings group ("Organization", "Rules", …) of the section being shown, for the heading band. */
// eslint-disable-next-line react-refresh/only-export-components
export const SettingsGroupContext = createContext<string | null>(null);

/**
 * Heading band of a settings section (release 5, owner item 3): tinted, with the group as an
 * eyebrow, so sections are easy to tell apart. A second band in the same section (`sub`) is
 * the heading of a part of it.
 */
export function SectionHead({ title, text, action, sub, id }: { title: string; text: string; action?: ReactNode; sub?: boolean; id?: string }) {
  const group = useContext(SettingsGroupContext);
  return (
    <div className={`settings-head${sub ? ' settings-head--sub' : ''}`} id={id}>
      <div className="page-head__text">
        {group && !sub ? <span className="settings-head__eyebrow">{group}</span> : null}
        {sub ? <h3 className="settings-head__title">{title}</h3> : <h2 className="settings-head__title">{title}</h2>}
        <p className="secondary settings-head__text">{text}</p>
      </div>
      {action ? <div className="settings-head__action">{action}</div> : null}
    </div>
  );
}

export function ConfirmDelete({ title, text, pending, onConfirm, onClose }: { title: string; text: ReactNode; pending: boolean; onConfirm: () => void; onClose: () => void }) {
  return (
    <Modal
      title={title}
      onClose={onClose}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} data-autofocus="">
            Cancel
          </Button>
          <Button variant="danger" loading={pending} onClick={onConfirm}>
            Delete
          </Button>
        </>
      }
    >
      <p className="secondary">{text}</p>
    </Modal>
  );
}
