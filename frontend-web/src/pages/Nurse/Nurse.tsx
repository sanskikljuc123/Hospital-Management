import { useEffect, useState } from "react";
import { useSelector } from "react-redux";
import { Alert, Button, Popconfirm, Space, Table, Tooltip, message } from "antd";
import type { TableProps } from "antd";
import Title from "antd/es/typography/Title";
import { HiOutlineLogout, HiOutlinePencilAlt, HiOutlinePlus, HiOutlineSwitchHorizontal } from "react-icons/hi";
import DrawerComponent from "../../components/atoms/drawer/DrawerComponent";
import {
  fetchDepartments,
  selectDepartments,
  selectDepartmentsStatus,
} from "../../features/department/departmentSlice";
import {
  addNurse,
  assignNurse,
  endNurseAssignment,
  fetchNurse,
  fetchNurses,
  selectNurseError,
  selectNurses,
  selectNurseStatus,
  updateNurse,
} from "../../features/nurse/nurseSlice";
import { store } from "../../store/store";
import type { Nurse } from "../../types/Nurse";
import { formatLocal } from "../Appointment/localTime";
import { departmentLabel } from "../departmentLabel";
import AssignmentForm from "./AssignmentForm";
import NurseForm from "./NurseForm";
import { assignmentLabel } from "./assignmentEnd";
import { LINKED_PREFIX, WAITING_FOR_SIGN_IN } from "../accountLink";

// Shared with the Doctors page (Q-147); kept here too, where the nurse tests import them.
export { LINKED_PREFIX, WAITING_FOR_SIGN_IN };
export const END_ASSIGNMENT_CONFIRM = "End this assignment? The nurse loses access to that department's patients now.";

type Drawer = { mode: "create" } | { mode: "edit"; nurse: Nurse } | { mode: "assign"; nurse: Nurse } | undefined;

/**
 * Nurse profiles and their temporary assignments (RISK_REGISTER Q-139, Q-140; BUSINESS_FLOWS F-17). Admin only: the
 * route exists only for a role that may list nurses (PrivateRoutes.tsx), and the API refuses everyone else (R-005).
 * A nurse's department and assignment decide whose medical records she reads, so every change waits for the API.
 */
const NursePage: React.FC = () => {
  const nurses = useSelector(selectNurses);
  const status = useSelector(selectNurseStatus);
  const error = useSelector(selectNurseError);
  const departments = useSelector(selectDepartments);
  const departmentsStatus = useSelector(selectDepartmentsStatus);
  const [drawer, setDrawer] = useState<Drawer>();

  // Stryker disable ArrayDeclaration: the empty dependency list runs the effect once; a constant one ("Stryker was
  // here") does the same, so that mutant is equivalent.
  useEffect(() => {
    store.dispatch(fetchNurses());
    store.dispatch(fetchDepartments());
  }, []);
  // Stryker restore ArrayDeclaration

  const hasAssignment = (row: Nurse) => row.assignmentEndsAt != null;

  const openEdit = (row: Nurse) =>
    // The form starts from the nurse as stored now, not from a row another admin may have changed since (Q-C); if
    // that load fails, the reason is shown and no form opens.
    store
      .dispatch(fetchNurse(row.id))
      .unwrap()
      .then((current) => setDrawer({ mode: "edit", nurse: current }))
      .catch((reason: string) => message.error(reason));

  const endAssignment = (row: Nurse) =>
    store
      .dispatch(endNurseAssignment(row.id))
      .unwrap()
      .then(() => message.success("Assignment ended"))
      .catch((reason: string) => {
        // The assignment may have ended by time or been ended by another admin: show why and load the true state.
        message.error(reason);
        return store.dispatch(fetchNurses());
      });

  const columns: TableProps<Nurse>["columns"] = [
    { title: "First name", dataIndex: "firstName", key: "firstName" },
    { title: "Last name", dataIndex: "lastName", key: "lastName" },
    {
      title: "Department",
      key: "departmentId",
      render: (_, row) => departmentLabel(row.departmentId, departments, departmentsStatus),
    },
    { title: "Assigned to", key: "assigned", render: (_, row) => assignmentLabel(row, departments, departmentsStatus) },
    {
      title: "Assignment ends",
      key: "assignmentEndsAt",
      render: (_, row) => (row.assignmentEndsAt ? formatLocal(row.assignmentEndsAt) : ""),
    },
    {
      // Linked at the nurse's first sign-in by her email (Q-146 5); the list itself says to which account.
      title: "Account",
      key: "account",
      render: (_, row) => (row.linkedUserName ? `${LINKED_PREFIX}${row.linkedUserName}` : WAITING_FOR_SIGN_IN),
    },
    {
      title: "Action",
      key: "action",
      render: (_, row) => (
        <Space size='middle'>
          <Tooltip title='Edit'>
            <Button aria-label='Edit' onClick={() => openEdit(row)} icon={<HiOutlinePencilAlt />} />
          </Tooltip>
          {hasAssignment(row) ? (
            <Popconfirm title={END_ASSIGNMENT_CONFIRM} okText='End assignment' onConfirm={() => endAssignment(row)}>
              <Tooltip title='End assignment'>
                <Button aria-label='End assignment' icon={<HiOutlineLogout />} />
              </Tooltip>
            </Popconfirm>
          ) : (
            <Tooltip title='Assign'>
              <Button
                aria-label='Assign'
                onClick={() => setDrawer({ mode: "assign", nurse: row })}
                icon={<HiOutlineSwitchHorizontal />}
              />
            </Tooltip>
          )}
        </Space>
      ),
    },
  ];

  const titles = { create: "Create a nurse", edit: "Edit nurse", assign: "Assign to another department" };

  return (
    <div className='service-container'>
      <div className='service-container--header'>
        <Title level={4}>Nurses</Title>
        <Button type='primary' icon={<HiOutlinePlus />} onClick={() => setDrawer({ mode: "create" })}>
          Add a new nurse
        </Button>
      </div>
      {status === "failed" ? (
        <Alert type='error' showIcon message='The nurses could not be loaded.' description={error} />
      ) : (
        <Table loading={status === "loading"} columns={columns} dataSource={nurses} rowKey='id' pagination={false} />
      )}
      <DrawerComponent
        isOpen={drawer !== undefined}
        title={drawer ? titles[drawer.mode] : ""}
        handleClose={() => setDrawer(undefined)}
        content={
          drawer?.mode === "create" ? (
            <NurseForm
              onSubmit={async (body) => {
                // The drawer closes only once the API saved it; a refusal keeps the input, and the form shows why (R-062).
                await store.dispatch(addNurse(body)).unwrap();
                message.success("Nurse created");
                setDrawer(undefined);
              }}
            />
          ) : drawer?.mode === "edit" ? (
            <NurseForm
              key={drawer.nurse.id}
              nurse={drawer.nurse}
              onSubmit={async (body) => {
                await store.dispatch(updateNurse({ id: drawer.nurse.id, body })).unwrap();
                message.success("Nurse saved");
                setDrawer(undefined);
              }}
            />
          ) : drawer?.mode === "assign" ? (
            <AssignmentForm
              key={drawer.nurse.id}
              nurse={drawer.nurse}
              onSubmit={async (body) => {
                try {
                  await store.dispatch(assignNurse({ id: drawer.nurse.id, body })).unwrap();
                  message.success("Nurse assigned");
                  setDrawer(undefined);
                } catch (reason) {
                  message.error(reason as string);
                }
              }}
            />
          ) : null
        }
      />
    </div>
  );
};

export default NursePage;
