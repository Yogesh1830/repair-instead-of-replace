/* Public Bengaluru provider directory + browser-only demo registration. */
const PUBLIC_PROVIDERS = [
 {name:'Pro Tek India',area:'RT Nagar',services:['AC','Refrigerator','Washing Machine','Microwave','Mobile','Laptop','Electrician'],phone:'+919449998361',address:'#72, R T Nagar Main Road, Bengaluru 560032',website:'https://pro-tek-india.com/',source:'Business website'},
 {name:'Uniq Servicing',area:'Hennur Main Road',services:['Washing Machine','Refrigerator','AC','Microwave'],phone:'+919008800480',address:'No. 2 Kacharkanahalli, Hennur Main Road, Bengaluru 560043',source:'Public business listing'},
 {name:'Maruthi Appliance Care',area:'Kodathi',services:['AC','Refrigerator','Washing Machine','Microwave','Water Purifier'],phone:'+918050528681',address:'Shop No. 3, 140/9, Kodathi Village Road, Bengaluru 560035',source:'Public business listing'},
 {name:'Unique Appliances Care',area:'RT Nagar',services:['AC','Refrigerator','Washing Machine','Microwave','TV'],phone:'+918618218021',address:'Narayana Store Building, V. Nagenahalli Main Road, RT Nagar, Bengaluru 560032',source:'Public business listing'},
 {name:'Sai Refrigeration',area:'Kammanahalli',services:['AC','Refrigerator','Washing Machine'],phone:'+917077594191',address:'Kammanahalli Main Road, Bengaluru 560043',source:'Public business listing'},
 {name:'Guru Refrigerator & Washing Machine Services',area:'Hoodi / KR Puram',services:['Refrigerator','Washing Machine','Microwave'],phone:'+917829070815',address:'10th Cross Road, Hoodi, Bengaluru 560048',source:'Public business listing'},
 {name:'Excellent Cool Service Point',area:'Marathahalli / AECS Layout',services:['Refrigerator','Washing Machine'],phone:'+917829043467',address:'ITPL Main Road, AECS Layout, Marathahalli, Bengaluru 560037',source:'Public business listing'},
 {name:'Zulfi Smart Services',area:'Adugodi',services:['Refrigerator','AC','Microwave','TV','Washing Machine'],phone:'+919742313559',address:'#17/1, 1st Cross, Chinanpalya, Adugodi, Bengaluru 560030',source:'Public business listing'},
 {name:'AS Refrigeration',area:'Hosapalaya',services:['AC','Refrigerator','Washing Machine','Microwave','TV'],phone:'+917406467676',address:'7th Cross, Hosapalaya, Bengaluru 560068',source:'Public business listing'},
 {name:'Karnataka Refrigerator 2',area:'Doddabommasandra',services:['Refrigerator','Washing Machine','AC'],phone:'+918553804584',address:'Doddabommasandra, Ramchandrapura Main Road, Bengaluru 560013',source:'Public business listing'},
 {name:'Shivaloka Service Center',area:'Thubarahalli / Whitefield',services:['Refrigerator','Washing Machine','Microwave'],phone:'+919483852001',address:'Near ICICI Bank Bus Stop, Thubarahalli, Whitefield, Bengaluru 560066',source:'Public business listing'},
 {name:'UrbanFix Repair & Services',area:'Kadugondanahalli',services:['Washing Machine','AC','Refrigerator','Microwave'],phone:'+919620996822',address:'Chuna Lane, Kadugondanahalli, Bengaluru 560045',source:'Public business listing'},
 {name:'Tech Care',area:'Ramamurthy Nagar',services:['Refrigerator','Microwave','Washing Machine','TV','Water Purifier'],phone:'+919738782111',address:'7th Main Road, TC Palya Main Road, Ramamurthy Nagar, Bengaluru 560016',source:'Public business listing'},
 {name:'AP Enterprises',area:'Vijayanagar',services:['Washing Machine','AC','Refrigerator','Microwave'],phone:'+918310607847',address:'7th Cross Road, Hoshalli Extension, Vijayanagar, Bengaluru 560023',source:'Public business listing'},
 {name:'Sunshine Electronics',area:'Mallathahalli',services:['Washing Machine','AC','Refrigerator','Microwave'],phone:'+919036967655',address:'S.R. Complex, 5th Cross Road, Balaji Layout, Mallathahalli, Bengaluru 560056',source:'Public business listing'},
 {name:'A2Z Refrigeration & Washing Machine Service',area:'Kattigenahalli',services:['Refrigerator','Washing Machine','Microwave'],phone:'+918618874282',address:'Kovempu Nagar, Kattigenahalli, Bengaluru 560064',source:'Public business listing'}
];

// Electrical shop listings supplied with the project directory (rating snapshots).
const ELECTRICAL_SHOPS = [
 {name:'Mawar Electrical Services',area:'Kalkere / Horamavu',services:['Electrical repairs','Installations','Geyser','Appliance service'],phone:'+918050524488',address:'Anjaneya Temple, No. 315/A, Shop 2, 12th Main, Kalkere, Horamavu, Bengaluru, Karnataka 560036, India',rating:'4.9/5',reviews:'569 reviews',source:'Electrical shop directory snapshot'},
 {name:'Planet Electricals',area:'JP Nagar Phase 5',services:['Electrical repairs','Installations','Electrical contracting'],phone:'+919110819125',address:'15, 1st Cross Road, Vinayaka Nagar, Nanjundeswara Layout, JP Nagar Phase 5, Bengaluru, Karnataka 560078, India',rating:'4.7/5',reviews:'1,090 reviews',source:'Electrical shop directory snapshot'},
 {name:'OM Electricals',area:'Malleshpalya / Kaggadasapura',services:['Electrical supplies','Household appliance repairs'],phone:'+919845096442',address:'Kaggadasapura Main Road, Malleshpalya, Kaggadasapura, Bengaluru, Karnataka 560093, India',rating:'5.0/5',reviews:'383 reviews',source:'Electrical shop directory snapshot'},
 {name:'R K Electricals (Since 2004)',area:'Bellandur',services:['Electrical supplies','Fittings','Fans','Geysers','Repair support'],phone:'+919886428232',address:'955 Bellandur Gate, Sarjapur Main Road, near Reliance Digital, Bellandur, Bengaluru, Karnataka 560102, India',rating:'4.9/5',reviews:'1,146 reviews',source:'Electrical shop directory snapshot'}
];

const $=id=>document.getElementById(id);
let registeredTechs=[];
function allProviders(){return [...PUBLIC_PROVIDERS,...ELECTRICAL_SHOPS,...registeredTechs.map(p=>({...p,source:'Registered on this site',registered:true}))]}
function renderProviders(){
 const q=$('techSearch').value.trim().toLowerCase(), service=$('serviceFilter').value, area=$('areaFilter').value;
 const rows=allProviders().filter(p=>[p.name,p.area,p.address,...p.services].join(' ').toLowerCase().includes(q))
 .filter(p=>service==='all'||p.services.some(s=>s.toLowerCase().includes(service.toLowerCase())))
 .filter(p=>area==='all'||p.area===area);
 $('techCount').textContent=`Showing ${rows.length} repair ${rows.length===1?'provider':'providers'} · Bengaluru`;
 $('techGrid').innerHTML=rows.length?rows.map(p=>{
  const map='https://www.google.com/maps/search/?api=1&query='+encodeURIComponent((p.name+' '+p.address+' Bengaluru'));
  const phone=p.phone.replace(/[^+0-9]/g,'');
  return `<article class="tech-card"><div style="display:flex;justify-content:space-between;gap:8px;align-items:start"><span class="badge-eco">${p.registered?'Registered technician':'Public listing'}</span><span aria-label="Location">📍</span></div><h3>${escapeText(p.name)}</h3><div class="tech-meta"><strong>${escapeText(p.area)}</strong><br>${escapeText(p.address||'Address not provided')}<br>Services: ${escapeText(p.services.join(', '))}${p.details?`<br>${escapeText(p.details)}`:''}${p.rating?`<br><strong>★ ${escapeText(p.rating)}</strong> · ${escapeText(p.reviews||'Public rating snapshot')}`:''}</div><div class="tech-tags">${p.services.slice(0,4).map(s=>`<span class="tech-tag">${escapeText(s)}</span>`).join('')}</div><div class="tech-actions"><a class="btn btn-primary btn-sm" href="tel:${phone}">Call</a><a class="btn btn-secondary btn-sm" target="_blank" rel="noopener" href="https://wa.me/${phone.replace('+','')}">WhatsApp</a><a class="btn btn-secondary btn-sm" target="_blank" rel="noopener" href="${map}">Map</a></div><small class="tech-meta">${escapeText(p.source)} · Confirm service and charges directly.</small></article>`;
 }).join(''):'<div class="empty-state"><h3>No matching providers</h3><p>Try another service or Bengaluru locality.</p></div>';
}
function escapeText(v){return String(v??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));}
function initAreaOptions(){const areas=[...new Set(allProviders().map(p=>p.area))].sort();$('areaFilter').innerHTML='<option value="all">All Bengaluru areas</option>'+areas.map(a=>`<option value="${escapeText(a)}">${escapeText(a)}</option>`).join('');}
['techSearch','serviceFilter','areaFilter'].forEach(id=>$(id).addEventListener(id==='techSearch'?'input':'change',renderProviders));
$('techForm').addEventListener('submit',async e=>{
 e.preventDefault();
 const msg=$('registerMessage'), btn=e.target.querySelector('button[type="submit"]');
 const phone=$('providerPhone').value.replace(/[\s-]/g,'');
 if(!/^\+?\d{10,13}$/.test(phone)){msg.textContent='Enter a valid phone number.';return;}
 const password=$('providerPassword').value;
 if(password.length<8){msg.textContent='Password must be at least 8 characters.';return;}
 if(password!==$('providerPassword2').value){msg.textContent='Passwords do not match.';return;}
 const payload={name:$('providerName').value.trim(),phone,email:$('providerEmail').value.trim(),service:$('providerService').value,area:$('providerArea').value.trim(),address:$('providerAddress').value.trim(),details:$('providerDetails').value.trim(),password};
 if(!payload.name||!payload.area){msg.textContent='Please complete the required fields.';return;}
 btn.disabled=true;msg.textContent='Registering...';
 try{
  await registerTechnicianApi(payload);
  msg.textContent='You are registered. You now appear in the directory and in the technician list on the repair request form. Sign in from Login > Technician Login to see the requests assigned to you.';
  e.target.reset();await loadRegistered();
 }catch(err){msg.textContent=err.message;}
 finally{btn.disabled=false;}
});
async function loadRegistered(){try{registeredTechs=await fetchTechniciansApi();}catch{registeredTechs=[];}initAreaOptions();renderProviders();}
initAreaOptions();renderProviders();loadRegistered();
