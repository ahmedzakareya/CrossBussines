ID = 'ch20'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل العشرون', 'CHAPTER TWENTY', 'Chapter 20'
AR_TITLE, EN_TITLE = 'الحالة الثانية: زيارة المتابعة والوصفة', 'Case two: the follow-up visit and the prescription'
AR_TOC, EN_TOC = 'الحالة الثانية: زيارة المتابعة والوصفة', 'Case two: the follow-up visit'
AR_RUN, EN_RUN = 'الفصل العشرون · زيارة المتابعة', 'Chapter 20 · The follow-up visit'
AR_PATH = 'الطريق: <b>المرضى والاستقبال ← مكتب الاستقبال</b> للحضور والتأمين، ثم <b>العيادات ← قائمة الطبيب</b> للكشف والوصفة'
EN_PATH = 'The way: <b>Patients &amp; front desk › Front desk</b> for the arrival and the insurance, then <b>Clinics › Doctor worklist</b> for the visit and the prescription'
AR = '''
  <p class="open"><span class="w">استُدعي</span> المريض إلى زيارة متابعة يُوصف فيها المضاد الحيوي. فالزيارة الأولى وُقّعت بلا وصفة، والصيدلية لا تصرف إلا من وصفة زيارة موقّعة. والزيارة الجديدة تسير كما سارت الأولى: الحضور، ثم التحقق من التأمين، ثم الكشف.</p>
  <p>في <b>مكتب الاستقبال</b> يُبحث عن المريض برقم ملفه، ثم يُضغط <b>بدون موعد</b> في صفّه. فتفتح نافذة فيها نوع الزيارة (جديد، أو متابعة، أو إجراء، أو مرئي عن بعد)، وتحته كل طبيب حاضر اليوم مع عدد من ينتظره وأوقاته الخالية. يُختار نوع «متابعة»، ثم وقت عند طبيب الباطنة. ويسأل النظام: «حجز المريض الساعة 09:15 وتسجيل حضوره الآن؟». فيُحجز الموعد ويُسجَّل الحضور ويأخذ المريض رقم دوره في خطوة واحدة.</p>
  <p>والتحقق من التأمين يكون لكل زيارة على حدة، فلا تكفي موافقة الزيارة الأولى. ففي بطاقة المريض، تحت سطر شركة التأمين، زر <b>التأمين لهذه الزيارة</b>، ويُسجَّل فيه التحقق كما في <span class="xref" data-ref="ch13">الفصل الثالث عشر</span>: القرار، وطريقة التحقق، ومرجع شركة التأمين. وتقدير حصة المريض من كشف المتابعة 1.900 دينار.</p>
  <p>ثم يفتح الطبيب <b>قائمة الطبيب</b> ويختار اسمه من أعلاها، فيجد المريض بوقته ونوع زيارته «متابعة» وحالته «حضر». ويضغط <b>ابدأ الكشف</b>، فتفتح صفحة الزيارة. وفي جانبها نتائج المختبر وتقارير الأشعة السابقة، فيرى الطبيب ما قرّر على أساسه دون أن يغادر الصفحة. ويكتب الشكوى والقصة والفحص والعلامات الحيوية، ويختار التشخيص بالرمز، ويكتب الخطة.</p>
  <p>والوصفة في بطاقة <b>الروشتة</b>: يُضغط <b>إضافة دواء</b> لكل دواء، ويُختار الدواء من أدوية الصيدلية، فيظهر بجانبه «متوفر بالصيدلية» إن كان في مخزونها. ثم تُكتب الجرعة والمدة، ويمكن كتابتها بالإنجليزية أيضًا بزر <span class="ltr">EN</span>، ثم الكمية. وفي النهاية يضغط الطبيب <b>توقيع وإغلاق الزيارة</b>، ويسأل النظام: «توقيع وإغلاق هذه الزيارة؟ لا يمكن تعديلها بعد ذلك». فإذا وُقّعت ذهبت الوصفة إلى قائمة الصرف في الصيدلية برقم <span class="ltr">RX-000020</span>.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>الحضور</dt><dd>متابعة · خالد حسن، الباطنة · الساعة 09:15 · الدور <span class="ltr">A-004</span></dd>
    <dt>التأمين</dt><dd>مؤمَّن عليه · بوابة شركة التأمين · المرجع <span class="ltr">GIG-ELG-55187</span></dd>
    <dt>العلامات الحيوية</dt><dd>الضغط 138/86 · النبض 96 · الحرارة 38.2 · تشبّع الأكسجين 95%</dd>
    <dt>التشخيص</dt><dd><span class="ltr">J18.9</span> التهاب رئوي غير محدد (رئيسي)</dd>
    <dt>الوصفة</dt><dd>أموكسيسيلين/كلافولانيك 1 جم، 14 قرصًا: قرص مرتين يوميًا بعد الأكل، 7 أيام · باراسيتامول 500 ملغ، 24 قرصًا: قرصان كل 6 ساعات عند الحرارة، بحد أقصى 8 أقراص يوميًا</dd>
  </dl></aside>
  <figure><img src="img/52-case2-followup-walkin.png" alt=""><figcaption><span class="fn">الشكل 51</span>نافذة «بدون موعد»: نوع الزيارة «متابعة»، والأطباء الحاضرون اليوم بأوقاتهم الخالية.</figcaption></figure>
  <figure><img src="img/53-case2-followup-insurance.png" alt=""><figcaption><span class="fn">الشكل 52</span>التأمين لهذه الزيارة: جهة الدفع، وخدمات الزيارة، وتقدير حصة المريض، والتحقق قبل تسجيله.</figcaption></figure>
  <figure><img src="img/54-case2-followup-worklist.png" alt=""><figcaption><span class="fn">الشكل 53</span>قائمة الطبيب: المريض في زيارة متابعة، وقد حضر، وزر «ابدأ الكشف».</figcaption></figure>
  <figure><img src="img/55-case2-followup-rx.png" alt=""><figcaption><span class="fn">الشكل 54</span>الروشتة في الزيارة الموقّعة: الدواءان، وجرعة كلٍّ منهما ومدته، والكمية، وعلامة «متوفر بالصيدلية».</figcaption></figure>
  <figure><img src="img/56-case2-followup-journey.png" alt=""><figcaption><span class="fn">الشكل 55</span>رحلة المريض بعد توقيع زيارة المتابعة: التحصيل عند الشباك، ثم صرف الوصفة من الصيدلية.</figcaption></figure>
  <p>وبعد التوقيع تعرض نافذة الرحلة الخطوتين التاليتين بالترتيب: <b>تحصيل المبلغ عند الشباك</b>، ثم <b>صرف الوصفة من الصيدلية</b>. وهما موضوع الفصلين التاليين.</p>
'''
EN = '''
  <p class="open"><span class="w">The</span> patient was called back to a follow-up visit where the antibiotic is prescribed: the first visit was signed with no prescription, and the pharmacy dispenses only from a signed visit's prescription. The new visit goes as the first one did: arrival, then the insurance check, then the consultation.</p>
  <p>At the <b>Front desk</b>, the patient is found by MRN and <b>Walk-in</b> is pressed on the patient's row. A window opens with the visit type (New, Follow-up, Procedure or Video visit), and beneath it every doctor present today, with how many are waiting and the free times. “Follow-up” is chosen, then a time with the internist. The system asks: “Book the patient at 09:15 and record the arrival now?”. The appointment is booked, the arrival recorded and the queue number taken in one step.</p>
  <p>The insurance is checked for each visit; the first visit's check does not carry over. On the patient card, under the insurer's line, <b>Insurance for this visit</b> records the check as in chapter thirteen: the decision, how it was verified, and the insurer's reference. The patient's estimated share of the follow-up consultation is 1.900 KWD.</p>
  <p>The doctor then opens the <b>Doctor worklist</b> and picks the doctor's own name at its top. The patient is there with the time, the visit type “Follow-up” and the state “Arrived”. <b>Start</b> opens the visit page. At its side are the earlier laboratory results and imaging reports, so the doctor sees what the decision rests on without leaving the page. The doctor types the complaint, the history, the examination and the vital signs, picks the diagnosis by its code, and writes the plan.</p>
  <p>The prescription is on the <b>Prescription</b> card. <b>Add drug</b> adds a line per medicine. The medicine is chosen from the pharmacy's medicines, and “In the pharmacy” shows beside it when it is in stock. Then the dose and duration, which can also be written in English with the <span class="ltr">EN</span> button, and the quantity. Finally the doctor presses <b>Sign &amp; close visit</b>; the system asks: “Sign and close this visit? It cannot be edited afterwards.” Once signed, the prescription goes to the pharmacy's dispensing queue as <span class="ltr">RX-000020</span>.</p>
  <aside class="values"><h4>The values used</h4><dl>
    <dt>Arrival</dt><dd>Follow-up · Khaled Hassan, internal medicine · 09:15 · queue A-004</dd>
    <dt>Insurance</dt><dd>Insured · insurer's portal · reference GIG-ELG-55187</dd>
    <dt>Vital signs</dt><dd>BP 138/86 · pulse 96 · temperature 38.2 · SpO₂ 95%</dd>
    <dt>Diagnosis</dt><dd>J18.9 pneumonia, unspecified (primary)</dd>
    <dt>Prescription</dt><dd>Amoxicillin/clavulanate 1 g, 14 tablets: one tablet twice a day after food, 7 days · Paracetamol 500 mg, 24 tablets: two tablets every 6 hours for fever, at most 8 a day</dd>
  </dl></aside>
  <figure><img src="img/en/52-case2-followup-walkin.png" alt=""><figcaption><span class="fn">Figure 51.</span>The Walk-in window: the “Follow-up” type, and the doctors present today with their free times. (Opened on another test patient and closed: case two had already arrived today.)</figcaption></figure>
  <figure><img src="img/en/53-case2-followup-insurance.png" alt=""><figcaption><span class="fn">Figure 52.</span>Insurance for this visit: the payer, the visit's services, the patient's estimated share, and the last verification with its reference.</figcaption></figure>
  <figure><img src="img/en/54-case2-followup-worklist.png" alt=""><figcaption><span class="fn">Figure 53.</span>The doctor worklist: the patient on a follow-up visit, arrived, with the Start button.</figcaption></figure>
  <figure><img src="img/en/55-case2-followup-rx.png" alt=""><figcaption><span class="fn">Figure 54.</span>The prescription on the signed visit: the two medicines, the dose and duration of each, the quantity, and the “In the pharmacy” mark.</figcaption></figure>
  <figure><img src="img/en/56-case2-followup-journey.png" alt=""><figcaption><span class="fn">Figure 55.</span>The patient's journey once the follow-up visit is signed: the payment at the counter, then the prescription at the pharmacy. (The Arabic screen: the window shows once, at signing.)</figcaption></figure>
  <p>Once signed, the journey window shows the next two steps in order: <b>Collect the payment at the counter</b>, then <b>Dispense the prescription</b>. They are the next two chapters.</p>
'''
