import { Alert, Button, Popconfirm, Radio, Space, Table, TableProps, Tooltip } from "antd";
import Input, { SearchProps } from "antd/es/input";
import { useEffect, useState } from "react";
import { PatientsProps } from "./PatientsProps";
import Title from "antd/es/typography/Title";
import { HiOutlineEye, HiOutlinePencilAlt, HiOutlinePlus, HiOutlineReply, HiOutlineTrash } from "react-icons/hi";
import "./Patients.scss";
import { useCatalogueActions } from "../../../auth/access";
import { Patient } from "../../../types/Patient";
import { formatArchivedAt } from "../archivedAt";
import { patientServiceLabel } from "../../serviceLabel";

const Patients: React.FC<PatientsProps> = ({
  patients,
  status,
  handleViewPatient,
  handleEditPatient,
  handleDeletePatient,
  handleCreatePatient,
  view = "active",
  handleViewChange,
  handleRestorePatient,
  listError,
  handleReload,
}: PatientsProps) => {
  const archivedView = view === "archived";
  // Only the actions the signed-in roles may use are shown; the API refuses the others anyway (R-067, Q-015).
  const actions = useCatalogueActions("Patient");
  const { Search } = Input;
  const onSearch: SearchProps["onSearch"] = (value, _e, info) => console.log(info?.source, value);

  const [tableContent, setTableContent] = useState<Patient[]>([]);
  const [countPatients, setcountPatients] = useState(tableContent.length);

  useEffect(() => {
    // Keep the whole record: Edit and View receive the row, and a field dropped here would be missing from
    // the edit form and cleared by the API's PUT (e.g. email). The columns decide what is shown.
    const tableContent = patients.map((patient) => ({ ...patient }));
    setTableContent(tableContent);
    setcountPatients(tableContent.length);
  }, [patients]);

  const columns: TableProps<Patient>["columns"] = [
    {
      title: "ID",
      dataIndex: "id",
      key: "id",
      width: 50,
    },
    {
      title: "Last name",
      dataIndex: "lastName",
      key: "lastName",
    },
    {
      title: "First name",
      dataIndex: "firstName",
      key: "firstName",
    },
    {
      title: "Date of birth",
      dataIndex: "dateOfBirth",
      key: "dateOfBirth",
    },

    {
      title: "Phone number",
      dataIndex: "phone",
      key: "phone",
    },
    {
      // The service by name, from the patient's own data, never its id (Q-153 … Q-155).
      title: "Service",
      key: "service",
      render: (_text: unknown, record: Patient) => patientServiceLabel(record.serviceName),
    },
    // The archive time in the user's local time (RISK_REGISTER Q-098).
    ...(archivedView
      ? [
          {
            title: "Archived at",
            dataIndex: "archivedAt",
            key: "archivedAt",
            // Every patient of the archived list has the time (Q-095 C).
            render: (archivedAt: string) => formatArchivedAt(archivedAt),
          },
        ]
      : []),
    {
      title: "Action",
      key: "action",
      width: 160,
      render: (_text, record) => (
        <Space size='middle'>
          {actions.view && (
            <Tooltip title='View'>
              <Button
                aria-label='View'
                onClick={() => handleViewPatient(record)}
                className='table--action-btn'
                icon={<HiOutlineEye />}
              />
            </Tooltip>
          )}
          {archivedView && handleRestorePatient && (
            <Tooltip title='Restore'>
              <Popconfirm
                title='Restore this patient? They will be listed and bookable again.'
                onConfirm={() => handleRestorePatient(record.id)}
              >
                <Button aria-label='Restore' className='table--action-btn' icon={<HiOutlineReply />} />
              </Popconfirm>
            </Tooltip>
          )}
          {!archivedView && actions.edit && (
            <Tooltip title='Edit'>
              <Button
                aria-label='Edit'
                onClick={() => handleEditPatient(record)}
                className='table--action-btn'
                icon={<HiOutlinePencilAlt />}
              />
            </Tooltip>
          )}
          {!archivedView && actions.remove && (
            // Deleting archives the patient; their appointments and records stay (RISK_REGISTER Q-094).
            <Tooltip title='Delete'>
              <Popconfirm
                title='Archive this patient? Their appointments and records stay.'
                onConfirm={() => handleDeletePatient(record.id)}
              >
                <Button aria-label='Delete' className='table--action-btn' icon={<HiOutlineTrash />} />
              </Popconfirm>
            </Tooltip>
          )}
        </Space>
      ),
    },
  ];

  return (
    <div className='service-container'>
      <div className='service-container--header'>
        <Title level={4}>{listError !== undefined ? "Patients" : <> Total Patients number : {countPatients}</>}</Title>
        <div className='service-container--header-actions'>
          <Search
            className='service-container--header-actions-search'
            placeholder='input search text'
            allowClear
            onSearch={onSearch}
            style={{ width: 200 }}
          />
          {handleViewChange && (
            // Admin only: the page passes the handler when the roles may list archived patients (R-067).
            <Radio.Group
              optionType='button'
              value={view}
              onChange={(event) => handleViewChange(event.target.value)}
              options={[
                { label: "Active", value: "active" },
                { label: "Archived", value: "archived" },
              ]}
            />
          )}
          {!archivedView && actions.add && (
            <Button
              onClick={() => {
                handleCreatePatient();
              }}
              type='primary'
              icon={<HiOutlinePlus />}
            >
              Add a new Patient
            </Button>
          )}
        </div>
      </div>
      <div className='service-container--table'>
        {listError !== undefined ? (
          <Alert
            type='error'
            showIcon
            message={archivedView ? "The archived patients could not be loaded." : "The patients could not be loaded."}
            description={listError}
            action={<Button onClick={handleReload}>Try again</Button>}
          />
        ) : (
          <Table
            loading={status == "loading"}
            columns={columns}
            dataSource={tableContent}
            rowKey='id'
            pagination={false}
            scroll={{ y: 380 }}
          />
        )}
      </div>
    </div>
  );
};
export default Patients;
