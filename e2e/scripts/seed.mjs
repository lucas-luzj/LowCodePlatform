import { createHash, randomUUID } from 'node:crypto';
import { readFile, readdir } from 'node:fs/promises';
import path from 'node:path';
import { openClient } from './postgres.mjs';

const ADMIN_KEY = 'e2e-admin-key-7d8f2aa1-4e77-45a9-9c2c-3f6a8b4d91e0';
export const credentials = {
  admin: ADMIN_KEY,
  platformAdmin:
    process.env.E2E_PLATFORM_ADMIN_KEY || `e2e-platform-admin-key-${randomUUID()}`,
  operator: 'e2e-operator-key-2e7c8f91',
  manager: 'e2e-manager-key-4a18cd62',
  outsider: 'e2e-outsider-key-9b31ed47',
};

async function request(apiBaseUrl, route, apiKey, options = {}) {
  const response = await fetch(`${apiBaseUrl}${route}`, {
    method: options.method ?? 'GET',
    headers: {
      Accept: 'application/json',
      ...(options.body === undefined ? {} : { 'Content-Type': 'application/json' }),
      ...(apiKey ? { Authorization: `Bearer ${apiKey}` } : {}),
      ...(options.departmentId
        ? { 'X-Active-Department-Id': options.departmentId }
        : {}),
      ...(options.headers ?? {}),
    },
    body:
      options.body === undefined
        ? undefined
        : typeof options.body === 'string'
          ? options.body
          : JSON.stringify(options.body),
  });
  const text = await response.text();
  const body = text ? JSON.parse(text) : null;
  if (!options.allowedStatuses?.includes(response.status) &&
      (response.status < 200 || response.status >= 300)) {
    throw new Error(
      `${options.method ?? 'GET'} ${route} failed (${response.status}): ${text}`,
    );
  }
  return { response, body };
}

function apiKeyHash(key) {
  return createHash('sha256').update(key).digest('hex');
}

function operationDefinition() {
  return {
    operation_id: 'submit_sales_order',
    version: 1,
    name: '提交销售订单',
    description: '将草稿订单提交审批（E2E）',
    target: { entity_id: 'sales_order' },
    input_schema: {
      type: 'object',
      additionalProperties: false,
      required: ['confirm'],
      properties: { confirm: { type: 'boolean' } },
    },
    output_schema: { type: 'object' },
    preconditions: [
      {
        precondition_id: 'confirm_submit',
        expression: {
          kind: 'binary',
          op: 'eq',
          left: { kind: 'input_ref', path: 'confirm' },
          right: { kind: 'literal', value: true },
        },
        message: '提交需要确认',
      },
    ],
    authorization: { action: 'sales_order.submit' },
    invariants: [
      {
        invariant_id: 'status_becomes_submitted',
        expression: {
          kind: 'binary',
          op: 'eq',
          left: { kind: 'field_ref', field: 'business_status' },
          right: { kind: 'literal', value: 'submitted' },
        },
        message: '订单状态必须为 submitted',
      },
    ],
    rules: [],
    state_transitions: [{ field_id: 'business_status', from: 'draft', to: 'submitted' }],
    transaction_policy: { mode: 'single_transaction' },
    concurrency_policy: { mode: 'version', field_id: 'version' },
    idempotency_policy: {
      required: true,
      retention_seconds: 86400,
      scope: 'principal',
    },
    effects: [
      {
        type: 'set_field',
        field_id: 'business_status',
        value: { kind: 'literal', value: 'submitted' },
      },
    ],
    domain_events: [
      { event_type: 'sales_order.submitted', payload_schema: { type: 'object' } },
    ],
    audit_policy: { strong: true, sensitive_fields: [] },
    failure_policy: {
      business_rejection: 'Rejected',
      technical_failure: 'Failed',
      outcome_unknown: 'OutcomeUnknown',
      retry_on_unknown: false,
    },
    compensation_policy: { mode: 'none' },
  };
}

function inputRef(path) {
  return { kind: 'input_ref', path };
}

function setField(fieldId, path) {
  return { type: 'set_field', field_id: fieldId, value: inputRef(path) };
}

function createOutputSchema() {
  return {
    type: 'object',
    additionalProperties: false,
    required: ['record_id', 'version', 'data'],
    properties: {
      record_id: { type: 'string' },
      version: { type: 'integer' },
      data: { type: 'object' },
    },
  };
}

function failurePolicy() {
  return {
    business_rejection: 'Rejected',
    technical_failure: 'Failed',
    outcome_unknown: 'OutcomeUnknown',
    retry_on_unknown: false,
  };
}

function createCustomerDefinition() {
  return {
    operation_id: 'create_customer',
    operation_kind: 'create',
    version: 1,
    name: '创建客户',
    description: 'E2E 创建客户（统一写入入口）',
    target: { entity_id: 'customer' },
    input_schema: {
      type: 'object',
      additionalProperties: false,
      required: ['customer_code', 'name', 'contact_phone', 'address'],
      properties: {
        customer_code: { type: 'string' },
        name: { type: 'string' },
        contact_phone: { type: 'string' },
        address: { type: 'string' },
      },
    },
    output_schema: createOutputSchema(),
    preconditions: [],
    authorization: { action: 'customer.write' },
    invariants: [],
    rules: [],
    state_transitions: [],
    transaction_policy: { mode: 'single_transaction' },
    concurrency_policy: { mode: 'none' },
    idempotency_policy: { required: true, retention_seconds: 86400 },
    effects: [
      setField('customer_code', 'customer_code'),
      setField('name', 'name'),
      setField('contact_phone', 'contact_phone'),
      setField('address', 'address'),
    ],
    domain_events: [
      { event_type: 'customer.created', payload_schema: { type: 'object' } },
    ],
    audit_policy: { strong: true, sensitive_fields: [] },
    failure_policy: failurePolicy(),
    compensation_policy: { mode: 'none' },
  };
}

function workflowDefinition(departmentId) {
  return {
    workflow_id: 'e2e_sales_approval',
    version: 1,
    name: 'E2E 销售订单审批',
    steps: [
      {
        step_id: 'review',
        type: 'human_task',
        task: {
          title: 'E2E 销售订单审批',
          description: '由 E2E 经理认领并完成',
          candidate_roles: ['sales_manager'],
          candidate_departments: [departmentId],
          due_seconds: 3600,
          priority: 100,
          input_schema: {
            type: 'object',
            additionalProperties: false,
            required: ['decision'],
            properties: {
              decision: { type: 'string', enum: ['approved', 'rejected'] },
            },
          },
          input_property_bindings: [
            { property_name: 'decision', kind: 'workflow_only' },
          ],
        },
        transitions: [
          {
            to: 'done',
            when: {
              kind: 'binary',
              op: 'eq',
              left: { kind: 'field_ref', field: 'decision' },
              right: { kind: 'literal', value: 'approved' },
            },
          },
        ],
      },
      { step_id: 'done', type: 'end', transitions: [] },
    ],
  };
}

async function buildUiDefinition(root) {
  const samplePath = path.join(
    root,
    'definitions',
    'schemas',
    'ui',
    'samples',
    'ui-definition.valid.json',
  );
  const definition = JSON.parse(await readFile(samplePath, 'utf8'));
  definition.page_id = 'e2e_orders';
  definition.title = 'E2E 销售订单';
  definition.route.path = '/e2e-orders';
  definition.route.name = 'e2e_orders';
  definition.views[0].title = 'E2E 订单列表';
  definition.views[0].data_source.parameters.push(
    { name: 'entity_id', source: 'literal', value: 'sales_order' },
  );
  const ordersTable = definition.views[0].layout.children.find((child) => child.id === 'orders_table');
  ordersTable.component.props.row_actions = [{ id: 'submit', label: '提交订单' }];
  const openDetailInteraction = definition.interactions[0];
  definition.interactions = [
    openDetailInteraction,
    {
      interaction_id: 'submit_order',
      description: '通过正式 Operation 提交销售订单',
      trigger: { type: 'row_action', source_node_id: 'orders_table', event_key: 'submit' },
      input_mapping: [
        { target: 'confirm', source: 'literal', value: true },
        { target: 'expected_version', source: 'selection', path: 'selection.primary.version' },
      ],
      action: {
        type: 'command',
        command: {
          operation_id: 'submit_sales_order',
          operation_version: 1,
          target: { entity_id: 'sales_order', record_path: 'selection.primary' },
          idempotency: { mode: 'auto', required: true },
          timeout_ms: 30000,
        },
      },
      result_handling: {
        success: {
          feedback: { success: { message: '订单已提交', tone: 'success' } },
          refresh_bindings: ['orders_binding'],
        },
        rejected: {
          feedback: { error: { message: '业务条件不满足，订单未提交', tone: 'warning' } },
        },
        failed: {
          feedback: { error: { message: '提交失败', tone: 'error' } },
        },
        outcome_unknown: {
          feedback: { warning: { message: '结果待确认', tone: 'warning' } },
        },
      },
    },
  ];
  definition.layout.children[0].component.props.view_id = 'order_list_view';
  return definition;
}

async function seedAuthorization(connection) {
  const client = await openClient(connection);
  const ids = {
    departmentId: randomUUID(),
    platformAdminId: randomUUID(),
    operatorId: randomUUID(),
    managerId: randomUUID(),
    outsiderId: randomUUID(),
  };
  try {
    await client.query('BEGIN');
    await client.query(
      `INSERT INTO auth.department (id, code, name) VALUES ($1, 'e2e_sales', 'E2E 销售部')`,
      [ids.departmentId],
    );
    const roles = [
      [randomUUID(), 'platform_admin'],
      [randomUUID(), 'sales_operator'],
      [randomUUID(), 'sales_manager'],
      [randomUUID(), 'viewer'],
    ];
    for (const [id, code] of roles) {
      await client.query(
        `INSERT INTO auth.role (id, code, name) VALUES ($1, $2, $2)`,
        [id, code],
      );
    }
    const principals = [
      [ids.platformAdminId, 'e2e.platform_admin', credentials.platformAdmin, 'platform_admin', null],
      [ids.operatorId, 'e2e.operator', credentials.operator, 'sales_operator', ids.departmentId],
      [ids.managerId, 'e2e.manager', credentials.manager, 'sales_manager', ids.departmentId],
      [ids.outsiderId, 'e2e.outsider', credentials.outsider, 'viewer', ids.departmentId],
    ];
    for (const [id, username, key, role, scopeDepartmentId] of principals) {
      await client.query(
        `INSERT INTO auth.principal
          (id, username, display_name, department_id, api_key_hash, is_active)
         VALUES ($1, $2, $2, $3, $4, TRUE)`,
        [id, username, ids.departmentId, apiKeyHash(key)],
      );
      await client.query(
        `INSERT INTO auth.principal_role (principal_id, role_id, scope_department_id)
         SELECT $1, id, $3 FROM auth.role WHERE code = $2`,
        [id, role, scopeDepartmentId],
      );
      await client.query(
        `INSERT INTO auth.principal_department
          (principal_id, department_id, is_primary, is_manager, is_active)
         VALUES ($1, $2, TRUE, $3, TRUE)
         ON CONFLICT (principal_id, department_id) DO UPDATE
         SET is_primary = EXCLUDED.is_primary,
             is_manager = EXCLUDED.is_manager,
             is_active = EXCLUDED.is_active`,
        [id, ids.departmentId, role === 'sales_manager'],
      );
    }
    const application = await client.query(
      `SELECT id FROM definition.application WHERE application_code = 'sales_demo'`,
    );
    if (application.rowCount !== 1) {
      throw new Error('sales_demo application was not imported.');
    }
    const applicationId = application.rows[0].id;
    for (const entityCode of ['customer', 'sales_order']) {
      for (const roleCode of ['sales_operator', 'sales_manager']) {
        await client.query(
          `INSERT INTO auth.access_policy
            (id, application_id, entity_code, role_code, effect,
             record_scope_json, field_policies_json, allow_aggregate, priority, is_active)
           VALUES ($1, $2, $3, $4, 'permit', '{"kind":"all"}', '{}', TRUE, 100, TRUE)`,
          [randomUUID(), applicationId, entityCode, roleCode],
        );
      }
    }
    // A3 explicit resource authorization policies for sales_demo (viewer intentionally has none).
    const resourcePolicies = [
      ['application', 'sales_demo', 'access', 'platform_admin'],
      ['page', 'e2e_orders', 'design', 'platform_admin'],
      ['page', 'e2e_orders', 'publish', 'platform_admin'],
      ['application', 'sales_demo', 'access', 'sales_operator'],
      ['page', 'e2e_orders', 'read', 'sales_operator'],
      ['page', 'e2e_orders', 'interact', 'sales_operator'],
      ['application', 'sales_demo', 'access', 'sales_manager'],
      ['page', 'e2e_orders', 'read', 'sales_manager'],
      ['page', 'e2e_orders', 'interact', 'sales_manager'],
    ];
    for (const [resourceType, resourceId, action, subjectId] of resourcePolicies) {
      await client.query(
        `INSERT INTO auth.resource_policy
          (id, application_id, resource_type, resource_id, action, effect,
           subject_type, subject_id, department_scope, department_id, status)
         VALUES ($1, $2, $3, $4, $5, 'permit', 'role', $6, 'global', NULL, 'active')`,
        [randomUUID(), applicationId, resourceType, resourceId, action, subjectId],
      );
    }
    await client.query(
      `INSERT INTO auth.resource_policy_revision (application_id, revision, updated_at)
       VALUES ($1, 1, now())
       ON CONFLICT (application_id) DO UPDATE
       SET revision = GREATEST(auth.resource_policy_revision.revision, 1),
           updated_at = now()`,
      [applicationId],
    );
    await client.query('COMMIT');
    return { ...ids, applicationId };
  } catch (error) {
    await client.query('ROLLBACK');
    throw error;
  } finally {
    await client.end();
  }
}

async function seedDraftOrders(connection, {
  applicationId,
  departmentId,
  operatorId,
  customerId,
  orders,
}) {
  const client = await openClient(connection);
  try {
    await client.query('BEGIN');
    const entity = await client.query(
      `SELECT definition.id AS entity_id,
              published.version AS definition_version,
              COALESCE(mapping.mapping_version, next_mapping.mapping_version) AS mapping_version
       FROM definition.definition definition
       JOIN definition.definition_version published
         ON published.definition_id = definition.id AND published.status = 'published'
       LEFT JOIN business.storage_mapping mapping
         ON mapping.application_id = $1
        AND mapping.entity_id = definition.id
        AND mapping.definition_version = published.version
       CROSS JOIN LATERAL (
         SELECT COALESCE(MAX(mapping_version), 0) + 1 AS mapping_version
         FROM business.storage_mapping
         WHERE application_id = $1 AND entity_id = definition.id
       ) next_mapping
       WHERE definition.application_id = $1
         AND definition.definition_type = 'entity'
         AND definition.definition_code = 'sales_order'
       ORDER BY published.version DESC
       LIMIT 1`,
      [applicationId],
    );
    if (entity.rowCount !== 1) {
      throw new Error('Published sales_order definition or its mapping version could not be resolved.');
    }
    const { entity_id: entityId, definition_version: definitionVersion, mapping_version: mappingVersion } = entity.rows[0];
    const ids = [];
    for (const [orderNo, amount] of orders) {
      const recordId = randomUUID();
      await client.query(
        `INSERT INTO business.business_record
           (id, application_id, entity_id, definition_version, mapping_version,
            owner_department_id, owner_user_id, created_by, created_at,
            modified_by, modified_at, version, data)
         VALUES ($1, $2, $3, $4, $5, $6, $7, $7, now(), $7, now(), 1, $8::jsonb)`,
        [
          recordId,
          applicationId,
          entityId,
          definitionVersion,
          mappingVersion,
          departmentId,
          operatorId,
          JSON.stringify({
            order_no: orderNo,
            customer_id: customerId,
            order_date: '2026-12-28',
            business_status: 'draft',
            total_amount: { amount, currency: 'CNY' },
          }),
        ],
      );
      ids.push(recordId);
    }
    await client.query('COMMIT');
    return ids;
  } catch (error) {
    await client.query('ROLLBACK');
    throw error;
  } finally {
    await client.end();
  }
}

export async function seedE2e({ root, apiBaseUrl, connection }) {
  const packageDirectory = path.join(root, 'definitions', 'applications', 'sales-demo');
  const files = [];
  async function collect(directory) {
    for (const entry of await readdir(directory, { withFileTypes: true })) {
      const full = path.join(directory, entry.name);
      if (entry.isDirectory()) await collect(full);
      else if (entry.name.endsWith('.json')) files.push(full);
    }
  }
  await collect(packageDirectory);
  files.sort();
  const packageDocuments = await Promise.all(files.map((file) => readFile(file, 'utf8')));
  if (packageDocuments.length !== 8) {
    throw new Error(`Expected 8 sales-demo definitions, found ${packageDocuments.length}.`);
  }
  await request(apiBaseUrl, '/api/v1/management/packages/import', credentials.admin, {
    method: 'POST',
    body: `[${packageDocuments.join(',')}]`,
  });
  for (const [type, id] of [
    ['entity', 'customer'],
    ['entity', 'product'],
    ['entity', 'sales_order'],
    ['entity', 'sales_order_item'],
    ['relationship', 'customer_orders'],
    ['relationship', 'order_items'],
    ['relationship', 'item_product'],
  ]) {
    await request(
      apiBaseUrl,
      `/api/v1/management/definitions/sales_demo/${type}/${id}/publish`,
      credentials.admin,
      { method: 'POST' },
    );
  }

  const ids = await seedAuthorization(connection);
  for (const definition of [operationDefinition(), createCustomerDefinition()]) {
    await request(apiBaseUrl, '/api/v1/management/operations', credentials.admin, {
      method: 'POST',
      body: { application_code: 'sales_demo', definition },
    });
    await request(
      apiBaseUrl,
      `/api/v1/management/operations/sales_demo/${definition.operation_id}/publish`,
      credentials.admin,
      { method: 'POST' },
    );
  }

  const uiDefinition = await buildUiDefinition(root);
  await request(
    apiBaseUrl,
    '/api/v1/management/applications/sales_demo/ui-definitions/e2e_orders',
    credentials.platformAdmin,
    {
      method: 'PUT',
      body: { base_revision: 0, definition: uiDefinition },
    },
  );
  // Runtime UI reads only explicitly published definitions (D6-S1B-1 transitional publish
  // gate); editing a published page reverts it to draft.
  await request(
    apiBaseUrl,
    '/api/v1/management/applications/sales_demo/ui-definitions/e2e_orders/publish',
    credentials.platformAdmin,
    {
      method: 'POST',
      body: { expected_revision: 1 },
    },
  );

  const workflow = workflowDefinition(ids.departmentId);
  await request(apiBaseUrl, '/api/v1/management/workflows', credentials.admin, {
    method: 'POST',
    body: { application_code: 'sales_demo', definition: workflow },
  });
  await request(
    apiBaseUrl,
    '/api/v1/management/workflows/sales_demo/e2e_sales_approval/publish',
    credentials.admin,
    { method: 'POST' },
  );

  // Business records are created through the unified Operation entry point (legacy direct
  // record writes are permanently disabled with 403 LEGACY_WRITE_DISABLED).
  const customer = await request(
    apiBaseUrl,
    '/api/v1/runtime/applications/sales_demo/operations/create_customer/execute',
    credentials.operator,
    {
      method: 'POST',
      departmentId: ids.departmentId,
      body: {
        input: {
          customer_code: 'E2E-CUST-001',
          name: 'E2E 客户',
          contact_phone: '13800138000',
          address: 'E2E 地址',
        },
        idempotency_key: 'e2e-seed-create-customer-1',
      },
    },
  );
  const customerId = customer.body.output?.record_id;
  if (typeof customerId !== 'string' || customerId.length === 0) {
    throw new Error(
      `create_customer did not return a record_id: ${JSON.stringify(customer.body)}`,
    );
  }
  // Draft sales orders are seeded as fixture rows: Operation create effects are restricted to
  // scalar/list expression values, so they cannot yet build the object-valued money field
  // (sales_order.total_amount = { amount, currency }). No legacy write endpoint is called.
  const orders = await seedDraftOrders(connection, {
    applicationId: ids.applicationId,
    departmentId: ids.departmentId,
    operatorId: ids.operatorId,
    customerId,
    orders: [
      ['E2E-SO-001', '100.00'],
      ['E2E-SO-002', '200.00'],
    ],
  });

  const started = await request(
    apiBaseUrl,
    '/api/v1/runtime/applications/sales_demo/workflows/e2e_sales_approval/start',
    credentials.operator,
    {
      method: 'POST',
      departmentId: ids.departmentId,
      body: {
        business_key: 'E2E-SO-001',
        target_entity_id: 'sales_order',
        target_record_id: orders[0],
        input: { order_no: 'E2E-SO-001' },
      },
    },
  );
  const startedTasks = started.body.human_tasks ?? started.body.humanTasks;
  if (!Array.isArray(startedTasks) || startedTasks.length !== 1) {
    throw new Error(`Workflow start did not return one human task: ${JSON.stringify(started.body)}`);
  }
  const forbiddenStarted = await request(
    apiBaseUrl,
    '/api/v1/runtime/applications/sales_demo/workflows/e2e_sales_approval/start',
    credentials.operator,
    {
      method: 'POST',
      departmentId: ids.departmentId,
      body: {
        business_key: 'E2E-SO-002',
        target_entity_id: 'sales_order',
        target_record_id: orders[1],
        input: { order_no: 'E2E-SO-002' },
      },
    },
  );
  const forbiddenTasks =
    forbiddenStarted.body.human_tasks ?? forbiddenStarted.body.humanTasks;
  if (!Array.isArray(forbiddenTasks) || forbiddenTasks.length !== 1) {
    throw new Error(
      `Forbidden workflow start did not return one human task: ${JSON.stringify(forbiddenStarted.body)}`,
    );
  }
  return {
    ...ids,
    credentials,
    orderIds: orders,
    taskId: startedTasks[0].id,
    instanceId: started.body.instance.id,
    forbiddenTaskId: forbiddenTasks[0].id,
    forbiddenInstanceId: forbiddenStarted.body.instance.id,
  };
}
