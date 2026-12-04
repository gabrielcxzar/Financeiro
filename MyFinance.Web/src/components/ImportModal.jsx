import React, { useEffect, useState } from 'react';
import { Alert, Button, Input, List, Modal, Select, Upload, message, Grid, Steps, Table, Tag, Statistic, Row, Col, Tabs, Space } from 'antd';
import { InboxOutlined, GoogleOutlined, SyncOutlined } from '@ant-design/icons';
import api from '../services/api';

const { Dragger } = Upload;
const { useBreakpoint } = Grid;
const statusLabels = { imported: 'Pronto', needs_review: 'Em revisão', probable_duplicate: 'Duplicado', duplicate: 'Duplicado', ignored: 'Ignorado', committed: 'Confirmado' };

export default function ImportModal({ visible, onClose, onSuccess }) {
  const [accounts, setAccounts] = useState([]);
  const [selectedAccount, setSelectedAccount] = useState(null);
  const [fileList, setFileList] = useState([]);
  const [batch, setBatch] = useState(null);
  const [gmailBatches, setGmailBatches] = useState([]);
  const [gmailStatus, setGmailStatus] = useState(null);
  const [mode, setMode] = useState('file');
  const [step, setStep] = useState(0);
  const [loading, setLoading] = useState(false);
  const [syncResult, setSyncResult] = useState(null);
  const [categories, setCategories] = useState([]);
  const [review, setReview] = useState(null);
  const screens = useBreakpoint();

  const loadGmail = async () => {
    try {
      const [status, batches] = await Promise.all([api.get('/integrations/gmail/status'), api.get('/integrations/gmail/batches')]);
      setGmailStatus(status.data);
      setGmailBatches(batches.data || []);
    } catch {
      setGmailStatus(null);
    }
  };

  useEffect(() => {
    if (!visible) return;
    api.get('/accounts').then((r) => setAccounts(r.data || [])).catch(() => message.error('Erro ao carregar contas'));
    setFileList([]); setSelectedAccount(null); setBatch(null); setStep(0); setMode('file'); setSyncResult(null); setReview(null);
    loadGmail();
  }, [visible]);

  const upload = async () => {
    if (!selectedAccount || !fileList.length) return message.error('Selecione a conta e o arquivo.');
    const form = new FormData(); form.append('file', fileList[0]); setLoading(true);
    try { const response = await api.post(`/import/upload?accountId=${selectedAccount}`, form, { headers: { 'Content-Type': 'multipart/form-data' } }); setBatch(response.data); setStep(1); }
    catch (error) { message.error(error.response?.data || 'Erro na importação.'); }
    finally { setLoading(false); }
  };

  const connectGmail = async () => {
    try { const response = await api.get('/integrations/gmail/connect'); window.location.assign(response.data.authorizationUrl); }
    catch (error) { message.error(error.response?.data || 'Gmail não configurado neste ambiente.'); }
  };

  const syncGmail = async () => {
    setLoading(true);
    try { const response = await api.post('/integrations/gmail/sync'); setSyncResult(response.data); await loadGmail(); }
    catch (error) { message.error(error.response?.data || 'Erro ao sincronizar o Gmail.'); }
    finally { setLoading(false); }
  };

  const openGmailBatch = async (id) => {
    setLoading(true);
    try { const response = await api.get(`/import/batches/${id}`); setBatch(response.data); setStep(1); }
    catch { message.error('Não foi possível abrir a prévia do lote.'); }
    finally { setLoading(false); }
  };

  const confirm = async () => {
    setLoading(true);
    try { await api.post(`/import/batches/${batch.batch.id}/confirm`); message.success('Importação confirmada.'); onSuccess(); onClose(); }
    catch (error) { message.error(error.response?.data || 'Erro ao confirmar importação.'); }
    finally { setLoading(false); }
  };

  const startReview = async (item) => {
    try {
      const { data } = await api.get('/categories');
      setCategories(data || []);
      setReview({ item, kind: item.reportingKind, categoryId: item.categoryId, targetAccountId: item.targetAccountId, justification: '' });
    } catch { message.error('Não foi possível carregar as categorias para revisão.'); }
  };

  const saveReview = async (ignore = false) => {
    setLoading(true);
    try {
      const path = `/import/items/${review.item.id}`;
      if (ignore) await api.post(`${path}/ignore`);
      else await api.post(`${path}/resolve`, {
        reportingKind: review.kind,
        categoryId: review.kind === 'normal' ? review.categoryId : undefined,
        targetAccountId: review.kind === 'invoice_payment' ? review.targetAccountId : undefined,
        justification: review.justification || undefined,
      });
      const { data } = await api.get(`/import/batches/${batch.batch.id}`);
      setBatch(data);
      setReview(null);
    } catch (error) { message.error(typeof error.response?.data === 'string' ? error.response.data : 'Erro ao salvar a revisão.'); }
    finally { setLoading(false); }
  };

  const canRefund = review && review.item.signedAmount > 0 && accounts.some((a) => a.id === review.item.accountId && a.isCreditCard);
  const canPayInvoice = review && review.item.signedAmount < 0 && accounts.some((a) => a.id === review.item.accountId && !a.isCreditCard);
  const reviewKinds = [
    { value: 'normal', label: 'Receita ou despesa' },
    { value: 'pass_through', label: 'Repasse de terceiros' },
    { value: 'internal_transfer', label: 'Transferência interna' },
    { value: 'technical_adjustment', label: 'Ajuste técnico' },
  ];
  if (canRefund) reviewKinds.push({ value: 'card_refund', label: 'Estorno de cartão' });
  if (canPayInvoice) reviewKinds.push({ value: 'invoice_payment', label: 'Pagamento de fatura' });

  const columns = [
    { title: 'Data', dataIndex: 'postedAt', render: (v) => new Date(v).toLocaleDateString('pt-BR', { timeZone: 'UTC' }) },
    { title: 'Descrição', dataIndex: 'memo' },
    { title: 'Valor', dataIndex: 'signedAmount', render: (v) => Number(v).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' }) },
    { title: 'Status', dataIndex: 'status', render: (v) => <Tag color={v === 'needs_review' ? 'orange' : ['probable_duplicate', 'duplicate'].includes(v) ? 'red' : 'green'}>{statusLabels[v] || v}</Tag> },
    { title: 'Ação', render: (_, item) => batch?.batch.status !== 'confirmed' && ['needs_review', 'imported'].includes(item.status)
      ? <Button type="link" size="small" onClick={() => startReview(item)}>Revisar</Button>
      : null },
  ];

  const preview = step === 1 && batch ? <>
    <Row gutter={12} style={{ marginBottom: 16 }}>{[[batch.batch.status === 'confirmed' ? 'Confirmados' : 'Prontos', batch.batch.importedCount], ['Revisão', batch.batch.reviewCount], ['Duplicados', batch.batch.duplicateCount], ['Ignorados', batch.batch.ignoredCount]].map(([title, value]) => <Col span={6} key={title}><Statistic title={title} value={value || 0} /></Col>)}</Row>
    {batch.reconciliation?.ledgerBalance != null && <p>Saldo oficial: <strong>{Number(batch.reconciliation.ledgerBalance).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })}</strong> · Diferença: {Number(batch.reconciliation.difference || 0).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })}</p>}
    <Table size="small" rowKey="id" columns={columns} dataSource={batch.items || []} pagination={{ pageSize: 6 }} />
    {batch.batch.status === 'confirmed' && <Alert type="info" showIcon message="Este lote já foi confirmado." />}
    {batch.batch.status !== 'confirmed' && batch.batch.reviewCount > 0 && <Alert type="warning" showIcon message="Revise ou ignore os itens pendentes para encerrar o lote." />}
    {review && <Space direction="vertical" style={{ display: 'flex', marginTop: 16 }}>
      <strong>{review.item.memo}</strong>
      {review.item.reason && <span>{review.item.reason}</span>}
      {review.item.totalInstallments > 1 && <span>Parcela {review.item.installmentNumber} de {review.item.totalInstallments}</span>}
      <Select aria-label="Classificação" value={review.kind} options={reviewKinds} onChange={(kind) => setReview({ ...review, kind })} style={{ width: '100%' }} />
      {review.kind === 'normal' && <Select aria-label="Categoria" placeholder="Selecione a categoria" value={review.categoryId}
        options={categories.filter((c) => c.type === review.item.resolvedType).map((c) => ({ value: c.id, label: c.name }))}
        onChange={(categoryId) => setReview({ ...review, categoryId })} style={{ width: '100%' }} />}
      {review.kind === 'invoice_payment' && <Select aria-label="Cartão pago" placeholder="Selecione o cartão pago" value={review.targetAccountId}
        options={accounts.filter((a) => a.isCreditCard).map((a) => ({ value: a.id, label: a.name }))}
        onChange={(targetAccountId) => setReview({ ...review, targetAccountId })} style={{ width: '100%' }} />}
      {review.kind === 'technical_adjustment' && <Input aria-label="Justificativa" value={review.justification} onChange={(event) => setReview({ ...review, justification: event.target.value })} />}
      <Space wrap>
        <Button type="primary" loading={loading} onClick={() => saveReview()}>Salvar revisão</Button>
        <Button disabled={loading} onClick={() => saveReview(true)}>Ignorar item</Button>
        <Button disabled={loading} onClick={() => setReview(null)}>Fechar revisão</Button>
      </Space>
    </Space>}
  </> : null;

  return <Modal title="Importar extrato" open={visible} onCancel={onClose} width={screens.md ? 760 : 'calc(100vw - 20px)'} destroyOnClose footer={step === 0 ? [<Button key="cancel" onClick={onClose}>Cancelar</Button>, mode === 'file' ? <Button key="upload" type="primary" loading={loading} onClick={upload}>Gerar prévia</Button> : null, mode === 'gmail' && gmailStatus?.connected ? <Button key="sync" type="primary" icon={<SyncOutlined />} loading={loading} onClick={syncGmail}>Sincronizar agora</Button> : null] : [<Button key="back" onClick={() => { setStep(0); setReview(null); }}>Voltar</Button>, <Button key="confirm" type="primary" loading={loading} disabled={!!review || batch?.batch.status === 'confirmed' || batch?.batch.reviewCount > 0} onClick={confirm}>Confirmar lote</Button>]}>
    <Tabs activeKey={mode} onChange={(key) => { setMode(key); setStep(0); setReview(null); }} items={[{ key: 'file', label: 'Arquivo' }, { key: 'gmail', label: 'Gmail', icon: <GoogleOutlined /> }]} />
    <Steps current={step} items={mode === 'gmail' ? [{ title: 'Gmail' }, { title: 'Prévia e revisão' }] : [{ title: 'Upload' }, { title: 'Prévia e revisão' }]} style={{ marginBottom: 24 }} />
    {step === 1 ? preview : mode === 'file' ? <>
      <Select aria-label="Conta ou cartão" style={{ width: '100%', marginBottom: 16 }} placeholder="Conta ou cartão" value={selectedAccount} onChange={setSelectedAccount} showSearch optionFilterProp="label" options={accounts.map((a) => ({ value: a.id, label: `${a.isCreditCard ? 'Cartão' : 'Conta'} · ${a.name}` }))} />
      <Dragger beforeUpload={(file) => { const ok = /\.(csv|xlsx|ofx)$/i.test(file.name); if (!ok) message.error('Apenas OFX, CSV ou XLSX.'); else setFileList([file]); return false; }} onRemove={() => setFileList([])} fileList={fileList}><p className="ant-upload-drag-icon"><InboxOutlined /></p><p className="ant-upload-text">Arraste OFX, CSV ou XLSX</p><p className="ant-upload-hint">A prévia não altera seus lançamentos.</p></Dragger>
    </> : <>
      {!gmailStatus?.enabled && <Alert type="info" showIcon message="Gmail não configurado neste ambiente." description="Configure as variáveis Google no backend para habilitar a conexão." />}
      {gmailStatus?.enabled && !gmailStatus.connected && <Button type="primary" icon={<GoogleOutlined />} onClick={connectGmail}>Conectar Gmail</Button>}
      {gmailStatus?.connected && <>
        <Alert type="success" showIcon message={`Conectado: ${gmailStatus.googleEmail || 'conta Google'}`} description="O Gmail é usado apenas para localizar anexos OFX. Todo lote exige revisão e confirmação humana." style={{ marginBottom: 16 }} />
        {syncResult && <Alert type={syncResult.ruleErrors ? 'warning' : 'success'} showIcon message="Sincronização concluída" description={<Space direction="vertical"><span>{syncResult.found} anexo(s) OFX encontrado(s) · {syncResult.newBatches} novo(s) lote(s) · {syncResult.alreadyProcessed} já processado(s) · {syncResult.invalid} inválido(s) · {syncResult.reviewItems} item(ns) aguardando revisão.</span>{syncResult.found === 0 && <span>Nenhum anexo OFX foi encontrado com as regras atuais.</span>}{syncResult.found > 0 && syncResult.newBatches === 0 && syncResult.alreadyProcessed > 0 && <span>Todos os extratos encontrados já haviam sido processados.</span>}{syncResult.newBatches > 0 && gmailBatches[0] && <Button size="small" type="link" onClick={() => openGmailBatch(gmailBatches[0].batchId)}>Revisar agora</Button>}</Space>} style={{ marginBottom: 16 }} />}
        <List bordered dataSource={gmailBatches} locale={{ emptyText: 'Nenhum lote Gmail encontrado.' }} renderItem={(item) => <List.Item actions={[<Button key="review" onClick={() => openGmailBatch(item.batchId)}>Revisar agora</Button>]}><List.Item.Meta title={item.fileName} description={`${item.reviewCount || 0} item(ns) em revisão · ${new Date(item.createdAt).toLocaleString('pt-BR')}`} /></List.Item>} />
      </>}
    </>}
  </Modal>;
}
