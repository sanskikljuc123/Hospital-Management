import { Button, Popconfirm, Space, Table, TableProps, Tooltip } from "antd";
import Input, { SearchProps } from "antd/es/input";
import { useEffect, useState } from "react";
import { PatientsProps } from "./PatientsProps";
import Title from "antd/es/typography/Title";
import { HiOutlineEye, HiOutlinePencilAlt, HiOutlinePlus, HiOutlineTrash } from "react-icons/hi";
import "./Patients.scss";
import { useCatalogueActions } from "../../../auth/access";
import { Patient } from "../../../types/Patient";

const Patients: React.FC<PatientsProps> = ({
  patients,
  status,
  handleViewPatient,
  handleEditPatient,
  handleDeletePatient,
  handleCreatePatient,
}: PatientsProps) => {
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
      title: "Service ID",
      dataIndex: "serviceId",
      key: "serviceId",
    },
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
          {actions.edit && (
            <Tooltip title='Edit'>
              <Button
                aria-label='Edit'
                onClick={() => handleEditPatient(record)}
                className='table--action-btn'
                icon={<HiOutlinePencilAlt />}
              />
            </Tooltip>
          )}
          {actions.remove && (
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
        <Title level={4}> Total Patients number : {countPatients}</Title>
        <div className='service-container--header-actions'>
          <Search
            className='service-container--header-actions-search'
            placeholder='input search text'
            allowClear
            onSearch={onSearch}
            style={{ width: 200 }}
          />
          {actions.add && (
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
        <Table
          loading={status == "loading"}
          columns={columns}
          dataSource={tableContent}
          rowKey='id'
          pagination={false}
          scroll={{ y: 380 }}
        />
      </div>
    </div>
  );
};
export default Patients;
