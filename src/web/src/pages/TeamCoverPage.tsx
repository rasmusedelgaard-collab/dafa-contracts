import { ButtonLink } from '../components';
import { useMe } from '../app/context';
import { TeamCover } from '../features/Cover';
import { NoAccess } from './NotFound';

/** Team cover for department heads, entity managers and administrators (release 5). */
export function TeamCoverPage() {
  const me = useMe();
  if (!me.canManageTeamCover && !me.roles.includes('Admin')) {
    return <NoAccess title="Team cover is for managers" text="Department heads and entity managers set cover for their people here. You can set cover for your own absence in My settings." />;
  }
  return (
    <div className="page rise" style={{ paddingTop: 10 }}>
      <div className="page-head">
        <div className="page-head__text">
          <h1 className="h1">Team cover</h1>
          <span className="page-sub">Who covers for the people in your team while they are away</span>
        </div>
        <div className="spacer" />
        <ButtonLink variant="secondary" to="/preferences#cover">
          My own cover
        </ButtonLink>
      </div>
      <TeamCover />
    </div>
  );
}
