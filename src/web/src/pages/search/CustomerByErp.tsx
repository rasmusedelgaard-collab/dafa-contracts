import { useQuery } from '@tanstack/react-query';
import { Navigate, useParams } from 'react-router-dom';
import { ApiError } from '../../api/api';
import { useApi } from '../../app/context';
import { Card, ErrorState, Skeleton } from '../../components';
import { NoAccess } from '../NotFound';

/** Shown when the ERP id does not match a counterparty in DAFA Contracts. */
export const CUSTOMER_NOT_FOUND = 'Customer not found in DAFA Contracts';

/**
 * Deep link from the CRM: `/customers/by-erp/:erpId`. Resolves the ERP customer id to the counterparty and
 * replaces the address with its page, so Back returns to the CRM. Rendered only once the user is signed in
 * (the app's sign-in keeps this address and comes back to it). The lookup returns only id and name; the
 * counterparty page applies the usual row access rules.
 */
export function CustomerByErp() {
  const { erpId = '' } = useParams();
  const api = useApi();
  const q = useQuery({
    queryKey: ['counterparty-by-erp', erpId] as const,
    queryFn: () => api.getCounterpartyByExternalId(erpId),
    enabled: erpId.trim().length > 0,
    retry: false,
  });

  if (erpId.trim().length > 0 && q.isLoading) {
    return (
      <div className="page" style={{ paddingTop: 10 }} role="status" aria-label="Opening customer">
        <Skeleton width={280} height={30} />
      </div>
    );
  }
  if (q.data) return <Navigate to={`/counterparties/${q.data.id}`} replace />;

  const status = q.error instanceof ApiError ? q.error.status : erpId.trim().length > 0 ? 0 : 404;
  if (status === 403) {
    return <NoAccess title="No access" text="You do not have access to this customer in DAFA Contracts. Ask an administrator if you need it." />;
  }
  if (status === 404) {
    return (
      <NoAccess
        title={CUSTOMER_NOT_FOUND}
        text={`No active customer in DAFA Contracts has the ERP customer ID "${erpId}". Check the ID in the ERP, or ask an administrator to add or update the counterparty.`}
      />
    );
  }
  if (status === 409) {
    return (
      <NoAccess
        title="More than one customer matches"
        text={`Several counterparties in DAFA Contracts have the ERP customer ID "${erpId}". An administrator must merge or correct them under Settings > Counterparties.`}
      />
    );
  }
  return (
    <div className="page rise" style={{ paddingTop: 10 }}>
      <Card>
        <ErrorState onRetry={() => void q.refetch()} />
      </Card>
    </div>
  );
}
